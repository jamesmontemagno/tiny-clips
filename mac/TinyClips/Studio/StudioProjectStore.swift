import AVFoundation
import CryptoKit
import Darwin
import Foundation
import ImageIO

// MARK: - Store Types

struct StudioCameraCreationInfo: Equatable, Sendable {
    var width: Int
    var height: Int
    var duration: Double
    var startOffset: Double

    init(width: Int, height: Int, duration: Double, startOffset: Double = 0) {
        self.width = width
        self.height = height
        self.duration = duration
        self.startOffset = startOffset
    }
}

struct StudioProjectCreationRequest: Equatable, Sendable {
    var name: String
    var screenWidth: Int
    var screenHeight: Int
    var screenDuration: Double
    var screenFrameRate: Double

    /// What each sound track of the screen file holds, in the file's order, or nil when the
    /// recorder cannot say (`sources.screen.audioTracks`).
    var screenAudioTracks: [String]?
    var camera: StudioCameraCreationInfo?
    var bubbleAnchor: StudioAnchor
    var clickOverlay: StudioClickOverlay
    var branding: Bool
    var appVersion: String

    /// The style the project starts with, or nil for the built-in look. Every section is applied.
    var style: StudioStyle?

    /// The corners the camera was in while recording, with the time it got to each. With
    /// `layoutMarkers` they become the project's scenes (section 9.1 of the format).
    var cameraCorners: [StudioCameraCornerEvent]

    /// The layouts chosen while recording, with the time of each.
    var layoutMarkers: [StudioLayoutMarker]
    var annotations: [StudioAnnotation] = []
    var moments: [Double] = []

    init(
        name: String = "",
        screenWidth: Int,
        screenHeight: Int,
        screenDuration: Double,
        screenFrameRate: Double = 30,
        screenAudioTracks: [String]? = nil,
        camera: StudioCameraCreationInfo? = nil,
        bubbleAnchor: StudioAnchor = .bottomRight,
        clickOverlay: StudioClickOverlay = StudioClickOverlay(),
        branding: Bool = false,
        appVersion: String,
        style: StudioStyle? = nil,
        cameraCorners: [StudioCameraCornerEvent] = [],
        layoutMarkers: [StudioLayoutMarker] = []
    ) {
        self.name = name
        self.screenWidth = screenWidth
        self.screenHeight = screenHeight
        self.screenDuration = screenDuration
        self.screenFrameRate = screenFrameRate
        self.screenAudioTracks = screenAudioTracks
        self.camera = camera
        self.bubbleAnchor = bubbleAnchor
        self.clickOverlay = clickOverlay
        self.branding = branding
        self.appVersion = appVersion
        self.style = style
        self.cameraCorners = cameraCorners
        self.layoutMarkers = layoutMarkers
    }
}

struct StudioFlatProjectRequest: Equatable, Sendable {
    var videoURL: URL
    var name: String
    var width: Int
    var height: Int
    var duration: Double
    var frameRate: Double
    var appVersion: String
    var copyVideo = false
    var identityBeforeReadingMetadata: StudioVideoSourceIdentity?

    init(videoURL: URL, name: String = "", width: Int, height: Int, duration: Double, frameRate: Double = 30, appVersion: String) {
        self.videoURL = videoURL
        self.name = name
        self.width = width
        self.height = height
        self.duration = duration
        self.frameRate = frameRate
        self.appVersion = appVersion
    }
}

struct StudioVideoSourceIdentity: Codable, Equatable, Sendable {
    var path: String
    var size: UInt64
    var modifiedAt: Date
    // Older copy records only have path, size and date.
    var volume: UInt64?
    var fileNumber: UInt64?

    func matches(_ current: Self) -> Bool {
        path == current.path && size == current.size && modifiedAt == current.modifiedAt
            && (volume == nil || volume == current.volume)
            && (fileNumber == nil || fileNumber == current.fileNumber)
    }
}

/// Why a project could not be saved as a folder, or opened from one.
enum StudioProjectFolderError: Error, Equatable, LocalizedError {
    /// The project is built around a video that is kept elsewhere, which a folder would not hold.
    case externalSource

    /// A file the project names is not in the folder. The name of the file.
    case missingFile(String)

    /// Something that is not a saved project is already where the folder would go.
    case destinationExists

    /// What was chosen is not a `.tinyclips` file, or a folder with exactly one in it.
    case notAProjectFile

    case staleEdit

    var errorDescription: String? {
        switch self {
        case .externalSource:
            return "A portable project must keep its media in the project folder. Import the missing video and save a new copy."
        case .missingFile(let name):
            return "\(name) is not in the project's folder. A .tinyclips file opens only next to the recordings it was saved with."
        case .destinationExists:
            return "There is already something with that name, and it is not a saved Tiny Clips project. Choose another name."
        case .notAProjectFile:
            return "Choose a .tinyclips file, or the folder that holds one."
        case .staleEdit:
            return "The project changed before this edit could be saved. Reopen it and try again."
        }
    }
}

struct StudioProjectPaths: Equatable, Sendable {
    var id: String
    var projectDirectory: URL
    var projectJSONURL: URL
    var screenURL: URL
    var cameraURL: URL?
    var eventsURL: URL
    var posterURL: URL
}

struct StudioProjectSummary: Equatable, Sendable {
    var id: String
    var name: String
    var createdAt: Date
    var lastOpenedAt: Date

    /// No video was ever exported from the project.
    var isDraft: Bool
    var isFlat: Bool
    var keepSources: Bool
    var sizeOnDisk: Int64
    var sourceExists: Bool

    /// Videos were exported and none of them is where it was saved any more. The project is
    /// then the only copy of the recording, as a draft is, and is treated as one: listed with
    /// the drafts, and never removed by cleanup.
    var exportMissing: Bool = false

    /// The project a take recorded with Record Another Segment was added to. That project keeps
    /// its own copy of the take; this draft is independent of it.
    var takeOf: StudioTakeDestination?

    /// How many of this project's recorded takes are still in the Library as their own drafts.
    var takeCount: Int = 0

    /// Whether the project has a plan of segments to record.
    var isPlanned: Bool = false

    /// Whether the project is a plan with nothing on its timeline yet, so there is nothing to play or export.
    var isPlanOnly: Bool = false

    /// How many of the plan's segments are still to record. 0 for a project without a plan.
    var openSegmentCount: Int = 0

    /// Whether cleanup may remove the project: a video exported from it is still where it was
    /// saved, the project is not pinned, it is not built around a video kept elsewhere, and it
    /// says when it was last opened. A project file without that time reads as the start of
    /// 1970, which would make the project the oldest there is and the first to go.
    var isRemovableByCleanup: Bool {
        !isDraft && !exportMissing && !keepSources && !isFlat
            && lastOpenedAt != Date(timeIntervalSince1970: 0)
    }
}

/// The project a recorded take was added to.
struct StudioTakeDestination: Equatable, Sendable {
    var projectID: String
    var name: String

    var libraryName: String {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? "Untitled Recording" : trimmed
    }
}

extension StudioProjectSummary {
    /// Links each recorded take to the readable project it was added to. A take used by several
    /// projects names the one worked on most recently.
    static func linkingTakes(_ summaries: [StudioProjectSummary], takeIDs: [String: Set<String>]) -> [StudioProjectSummary] {
        let byID = Dictionary(summaries.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        var destinations: [String: StudioProjectSummary] = [:]
        var counts: [String: Int] = [:]
        for (destinationID, takes) in takeIDs {
            guard let destination = byID[destinationID] else { continue }
            for take in takes where take != destinationID && byID[take] != nil {
                counts[destinationID, default: 0] += 1
                if let current = destinations[take],
                   current.lastUsedAt > destination.lastUsedAt
                    || (current.lastUsedAt == destination.lastUsedAt && current.id < destination.id) {
                    continue
                }
                destinations[take] = destination
            }
        }
        return summaries.map { summary in
            var linked = summary
            linked.takeOf = destinations[summary.id].map { StudioTakeDestination(projectID: $0.id, name: $0.name) }
            linked.takeCount = counts[summary.id] ?? 0
            return linked
        }
    }

    /// The kind shown beside a project in the Library.
    var libraryKind: String {
        if exportMissing { return "Export missing" }
        guard isDraft else { return "Project" }
        if isPlanned { return "Planned" }
        if let takeOf { return "Take for “\(takeOf.libraryName)”" }
        return "Draft"
    }

    /// How far the plan has come, for the Library. Nil for a project without a plan.
    var libraryPlanProgress: String? {
        guard isPlanned else { return nil }
        switch openSegmentCount {
        case 0: return "Nothing left to record"
        case 1: return "1 segment to record"
        default: return "\(openSegmentCount) segments to record"
        }
    }

    /// The line under the project's name in the Library. A plan's badge already says it is planned.
    func libraryDetail(date: String) -> String {
        var parts: [String] = isPlanned && libraryKind == "Planned" ? [] : [libraryKind]
        parts.append(date)
        if let libraryPlanProgress { parts.append(libraryPlanProgress) }
        return parts.joined(separator: " · ")
    }

    /// Added to a delete confirmation, so that deleting either side of a take is understood.
    var takeDeletionNote: String? {
        var notes: [String] = []
        if let takeOf { notes.append("“\(takeOf.libraryName)” keeps its own copy of this take and is not changed.") }
        switch takeCount {
        case 0: break
        case 1: notes.append("Its recorded take stays in the Library as a separate draft.")
        default: notes.append("Its \(takeCount) recorded takes stay in the Library as separate drafts.")
        }
        return notes.isEmpty ? nil : notes.joined(separator: " ")
    }
}

/// A project folder whose `project.json` is there and cannot be read.
extension StudioProjectSummary {
    var libraryName: String {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? "Untitled Recording" : trimmed
    }

    static func libraryProjects(from summaries: [StudioProjectSummary], matching search: String) -> [StudioProjectSummary] {
        let query = search.trimmingCharacters(in: .whitespacesAndNewlines)
        return summaries
            .filter { query.isEmpty || $0.libraryName.localizedStandardContains(query) }
            .sorted { $0.lastUsedAt == $1.lastUsedAt ? $0.id < $1.id : $0.lastUsedAt > $1.lastUsedAt }
    }

    /// When the project was last worked on: when it was last open, or failing that recorded.
    var lastUsedAt: Date { max(createdAt, lastOpenedAt) }

    /// Projects without an available export, including edits to an external video. Settings
    /// lists these as drafts even when the original video is already in the Clips Library.
    var isDraftOrLostItsExport: Bool { isDraft || exportMissing }

    /// The projects the Recent Captures menu lists beside the saved captures: those that hold
    /// the only copy of a recording that is still there to open. A project with an exported
    /// video is in that menu already, as the video, which opens its project.
    static func menuDrafts(from summaries: [StudioProjectSummary]) -> [StudioProjectSummary] {
        summaries.filter { $0.isDraftOrLostItsExport && !$0.isFlat && !$0.isPlanOnly && $0.sourceExists }
    }

    /// The planned projects the Studio start chooser offers to continue: those with a segment still
    /// to record whose recordings are there to open, the one worked on last first.
    static func continuablePlans(from summaries: [StudioProjectSummary]) -> [StudioProjectSummary] {
        summaries
            .filter { $0.isPlanned && $0.openSegmentCount > 0 && $0.sourceExists }
            .sorted { $0.lastUsedAt == $1.lastUsedAt ? $0.id < $1.id : $0.lastUsedAt > $1.lastUsedAt }
    }

    /// The projects an Open Recent menu lists: those that still have their recording, the one
    /// opened last first, without the project the menu belongs to. Projects opened at the same
    /// instant are in the order of their ids, so the menu does not shuffle.
    static func recent(
        from summaries: [StudioProjectSummary],
        excluding currentID: String?,
        limit: Int
    ) -> [StudioProjectSummary] {
        let listed = summaries
            .filter { $0.id != currentID && $0.sourceExists }
            .sorted { first, second in
                if first.lastOpenedAt != second.lastOpenedAt {
                    return first.lastOpenedAt > second.lastOpenedAt
                }
                return first.id < second.id
            }
        return Array(listed.prefix(max(0, limit)))
    }
}

struct StudioUnreadableProject: Equatable, Sendable {
    var id: String

    /// When the folder was made, which is when the recording started.
    var createdAt: Date
    var sizeOnDisk: Int64

    /// Whether a screen recording is in the folder to be saved out of it.
    var hasScreenRecording: Bool
}

struct StudioStorageSummary: Equatable, Sendable {
    let projectCount: Int
    let totalBytes: Int64
    let countedBytes: Int64
    var excludedBytes: Int64 { totalBytes - countedBytes }

    init(listing: StudioProjectListing) {
        projectCount = listing.summaries.count + listing.unreadable.count
        var total = listing.unreadable.reduce(Int64(0)) { $0 + max(0, $1.sizeOnDisk) }
        var counted: Int64 = 0
        for project in listing.summaries {
            let bytes = max(0, project.sizeOnDisk)
            total += bytes
            if project.isRemovableByCleanup { counted += bytes }
        }
        totalBytes = total
        countedBytes = counted
    }
}

struct StudioProjectListing: Equatable, Sendable {
    var summaries: [StudioProjectSummary] = []
    var unreadable: [StudioUnreadableProject] = []
}

/// A prepared edit owns only its newly installed, uniquely named files. Once accepted by the
/// editor those files belong to the project, even while an undo removes them from the manifest.
class StudioPreparedTimelineBase: @unchecked Sendable {
    let base: StudioProject
    private let lock = NSLock()
    private var finish: ((_ rollback: Bool) -> Void)?

    fileprivate init(base: StudioProject, finish: @escaping (Bool) -> Void) {
        self.base = base
        self.finish = finish
    }

    func finalize() { complete(rollback: false) }
    func rollback() { complete(rollback: true) }

    private func complete(rollback: Bool) {
        let action = lock.withLock {
            defer { finish = nil }
            return finish
        }
        action?(rollback)
    }

    deinit { rollback() }
}

/// An image or a video copied into a project for an annotation, with the project it is to be added to.
final class StudioPreparedAnnotationMedia: StudioPreparedTimelineBase, @unchecked Sendable {
    let source: StudioOverlaySource

    fileprivate init(base: StudioProject, source: StudioOverlaySource, finish: @escaping (Bool) -> Void) {
        self.source = source
        super.init(base: base, finish: finish)
    }
}

final class StudioPreparedTimelineImport: StudioPreparedTimelineBase, @unchecked Sendable {
    let source: StudioMediaSource
    let clip: StudioTimelineClip

    fileprivate init(base: StudioProject, source: StudioMediaSource, clip: StudioTimelineClip,
                     finish: @escaping (Bool) -> Void) {
        self.source = source
        self.clip = clip
        super.init(base: base, finish: finish)
    }
}

// MARK: - Store

final class StudioProjectStore {
    /// The store the app uses. One shared instance means its lock covers every caller.
    static let shared = StudioProjectStore()

    let rootURL: URL
    private let now: () -> Date
    private let fileManager: FileManager
    private let folderDateProvider: ((URL) -> Date?)?
    private let lock = NSLock()

    /// Projects open in an editor at this moment. Read and changed only with `lock` held.
    private var idsInUse: Set<String> = []
    private var exportCounts: [String: Int] = [:]
    /// A closed draft or a linked source can be in use by one or more in-flight imports.
    private var timelineImportUses: [UUID: Set<String>] = [:]

    init(
        rootURL: URL? = nil,
        now: @escaping () -> Date = Date.init,
        fileManager: FileManager = .default
    ) {
        self.rootURL = rootURL ?? Self.defaultRootURL(fileManager: fileManager)
        self.now = now
        self.fileManager = fileManager
        self.folderDateProvider = nil
    }

    init(
        rootURL: URL? = nil,
        now: @escaping () -> Date = Date.init,
        fileManager: FileManager = .default,
        folderDateProvider: @escaping (URL) -> Date?
    ) {
        self.rootURL = rootURL ?? Self.defaultRootURL(fileManager: fileManager)
        self.now = now
        self.fileManager = fileManager
        self.folderDateProvider = folderDateProvider
    }

    static func defaultRootURL(fileManager: FileManager = .default) -> URL {
        let base = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? fileManager.temporaryDirectory
        return base
            .appendingPathComponent(AppChannel.current.folderName, isDirectory: true)
            .appendingPathComponent("Projects", isDirectory: true)
    }

    func beginRecording() throws -> StudioProjectPaths {
        try withLock {
            let id = UUID().uuidString.lowercased()
            let paths = try pathsUnlocked(forID: id)
            try fileManager.createDirectory(at: paths.projectDirectory, withIntermediateDirectories: true)
            return paths
        }
    }

    func completeRecording(id: String, request: StudioProjectCreationRequest) throws -> StudioProject {
        try withLock {
            let recording = try buildDefaultProject(id: id, request: request)
            var project = StudioTimelineEditing.timelineProject(from: recording)
            project.schemaVersion = 4
            if !request.annotations.isEmpty {
                var overlays = recording.overlays
                overlays.annotations = request.annotations
                project.timeline?.clips[0].overlays = overlays
            }
            return try saveUnlocked(project, updatingModifiedAt: false)
        }
    }

    func paths(forID id: String) throws -> StudioProjectPaths {
        try withLock {
            try pathsUnlocked(forID: id)
        }
    }

    func paths(for project: StudioProject) throws -> StudioProjectPaths {
        try withLock {
            try pathsUnlocked(for: project)
        }
    }

    func exists(id: String) -> Bool {
        guard Self.isValidProjectID(id) else { return false }
        return withLock {
            fileManager.fileExists(atPath: projectDirectoryUnchecked(for: id).path)
        }
    }

    func load(id: String) throws -> StudioProject {
        try withLock {
            try loadUnlocked(id: id)
        }
    }

    @discardableResult
    func save(_ project: StudioProject) throws -> StudioProject {
        try withLock {
            try saveUnlocked(project, updatingModifiedAt: true)
        }
    }

    /// A prepared edit to a closed project must not overwrite a newer save or bypass an
    /// editor that opened during preparation.
    func save(_ project: StudioProject, replacing expected: StudioProject) throws -> StudioProject? {
        try withLock {
            guard project.id == expected.id, !idsInUse.contains(project.id),
                  try loadUnlocked(id: project.id) == expected else { return nil }
            return try saveUnlocked(project, updatingModifiedAt: true)
        }
    }

    func saveEdits(_ state: StudioEditableState, id: String, expected: StudioEditableState) throws -> StudioProject {
        try withLock {
            let live = try loadUnlocked(id: id)
            guard StudioEditableState(project: live) == expected else { throw StudioProjectFolderError.staleEdit }
            return try saveUnlocked(state.applied(to: live), updatingModifiedAt: true)
        }
    }

    static let untitledPlanName = "Untitled plan"

    /// Starts a planned project with nothing recorded (section 17 of the format): a blank plan with one
    /// segment to fill in, or the segments of a template. The root sources are a placeholder until
    /// the first take lands.
    func createPlannedProject(name: String, template: StudioPlanTemplate? = nil, style: StudioStyle? = nil,
                              appVersion: String) throws -> StudioProject {
        try withLock {
            let date = now()
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            var canvas = StudioCanvas()
            canvas.size = .fullHD
            var project = StudioProject(
                // Like a new recording, a new plan starts at v4, so captions or image annotations never upgrade it.
                schemaVersion: 4,
                id: UUID().uuidString.lowercased(),
                name: trimmed.isEmpty ? (template?.name ?? Self.untitledPlanName) : trimmed,
                createdAt: date,
                modifiedAt: date,
                lastOpenedAt: date,
                app: StudioAppInfo(platform: "macos", version: appVersion),
                sources: StudioSources(),
                canvas: canvas,
                screen: StudioScreenStyle(),
                camera: StudioCameraStyle(),
                scenes: [StudioScene(layout: .screen)]
            )
            style?.apply(to: &project, sections: StudioStyleSection.allSections)
            project.mediaSources = []
            project.timeline = StudioTimeline(clips: [])
            project.plan = StudioPlan(segments: [])
            if let template {
                project = try StudioPlanEditing.applyTemplate(project, template: template).project
            } else {
                project = try StudioPlanEditing.addSegments(project, details: [StudioSegmentDetails()]).project
            }
            return try saveUnlocked(project, updatingModifiedAt: false)
        }
    }

    /// Publishes an edit that takes media out of a project, such as deleting a take, and deletes the
    /// files nothing names any more. Unlike `saveEdits`, it cannot add or change the media that stays.
    func commitMediaRemoval(_ state: StudioEditableState, id: String, expected: StudioEditableState) throws -> StudioProject {
        try withLock {
            guard exportCounts[id] == nil else { throw StudioLibraryActionError.inUse }
            let live = try loadUnlocked(id: id)
            guard StudioEditableState(project: live) == expected else { throw StudioProjectFolderError.staleEdit }
            let proposal = state.applied(to: live)
            guard live.schemaVersion >= 2, proposal.schemaVersion >= 2 else {
                throw StudioProjectError.invalidProject("Media can only be removed from the timeline project it belongs to.")
            }
            let kept = Dictionary((live.mediaSources ?? []).map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
            guard (proposal.mediaSources ?? []).allSatisfy({ kept[$0.id] == $0 }),
                  proposal.timeline?.audioSources == live.timeline?.audioSources else {
                throw StudioProjectError.invalidProject("Removing media cannot add or change the recordings that stay.")
            }
            let allowed = Set(ownedFiles(live).map { $0.lowercased() })
            let directory = try pathsUnlocked(forID: id).projectDirectory
            // Promoting a take without events doesn't add media just because the legacy root
            // looks for events.json. An explicit reference or an actual file must still be owned.
            let hasDefaultEvents = try fileManager.contentsOfDirectory(atPath: directory.path)
                .contains { $0.caseInsensitiveCompare("events.json") == .orderedSame }
            let remaining = ownedFiles(proposal, includeImplicitEvents: hasDefaultEvents)
            guard remaining.allSatisfy({ allowed.contains($0.lowercased()) }) else {
                throw StudioProjectError.invalidProject("The proposal names media that is not in the project.")
            }

            let saved = try saveUnlocked(proposal, updatingModifiedAt: true)
            // The manifest no longer names them, so a file that cannot be deleted now is only left over.
            let stillOwned = Set(remaining.map { $0.lowercased() })
            for name in ownedFiles(live) where !stillOwned.contains(name.lowercased()) {
                guard (try? Self.validateAssetName(name)) != nil else { continue }
                let file = directory.appendingPathComponent(name)
                guard (try? isPlainFile(file)) == true else { continue }
                try? fileManager.removeItem(at: file)
            }
            return saved
        }
    }

    func delete(id: String) throws {
        try withLock {
            try deleteUnlocked(id: id)
        }
    }

    func deleteLibraryProject(id: String) throws {
        try withLock {
            let paths = try pathsUnlocked(forID: id)
            guard !idsInUse.contains(id) else { throw StudioLibraryActionError.inUse }
            // A recording that has not finished has a directory, but is not a library project.
            guard fileManager.fileExists(atPath: paths.projectJSONURL.path) else { throw CocoaError(.fileNoSuchFile) }
            try deleteUnlocked(id: id)
        }
    }

    /// Keep the saved folder's security scope alive until Finder has received the request.
    func withLibraryFolder<T>(id: String, perform: (URL) throws -> T) throws -> T {
        let paths = try paths(forID: id)
        guard fileManager.fileExists(atPath: paths.projectJSONURL.path) else { throw CocoaError(.fileNoSuchFile) }
        // A missing or unreadable destination record must not prevent opening the working folder.
        if let destination = try? savedDestination(id: id) {
            #if APPSTORE
            var stale = false
            if let bookmark = destination.bookmark,
               let folder = try? URL(resolvingBookmarkData: bookmark, options: [.withSecurityScope, .withoutUI],
                                     relativeTo: nil, bookmarkDataIsStale: &stale),
               folder.startAccessingSecurityScopedResource() {
                defer { folder.stopAccessingSecurityScopedResource() }
                if isAvailableFolder(folder) {
                    return try perform(folder)
                }
            }
            #else
            let folder = destination.file.deletingLastPathComponent()
            if isAvailableFolder(folder) { return try perform(folder) }
            #endif
        }
        return try perform(paths.projectDirectory)
    }

    private func isAvailableFolder(_ url: URL) -> Bool {
        var isDirectory: ObjCBool = false
        return fileManager.fileExists(atPath: url.path, isDirectory: &isDirectory)
            && isDirectory.boolValue && fileManager.isReadableFile(atPath: url.path)
    }

    @discardableResult
    func markOpened(id: String) throws -> StudioProject {
        try withLock {
            var project = try loadUnlocked(id: id)
            project.lastOpenedAt = now()
            return try saveUnlocked(project, updatingModifiedAt: false)
        }
    }

    /// Pins a project against automatic cleanup, or lets go of it again. It is written into the
    /// project on disk at once and is not one of the editor's edits: nothing undoes it.
    @discardableResult
    func setKeepSources(id: String, keepSources: Bool) throws -> StudioProject {
        try withLock {
            var project = try loadUnlocked(id: id)
            guard project.keepSources != keepSources else { return project }
            project.keepSources = keepSources
            return try saveUnlocked(project, updatingModifiedAt: false)
        }
    }

    func listSummaries() throws -> [StudioProjectSummary] {
        try withLock {
            try listSummariesUnlocked()
        }
    }

    /// Both sections of the Library, from the same directory walk and decode of each project.
    func listLibraryProjects() throws -> StudioProjectListing {
        try withLock {
            try listProjectsUnlocked(includingSummaries: true, includingUnreadable: true)
        }
    }

    /// The project folders whose `project.json` is there and cannot be read: damaged, or written
    /// by a newer version. `listSummaries()` leaves them out and cleanup leaves them alone, so
    /// this list is the only place they show up.
    func listUnreadableProjects() throws -> [StudioUnreadableProject] {
        try withLock {
            try listProjectsUnlocked(includingSummaries: false, includingUnreadable: true).unreadable
        }
    }

    /// The screen recording a project keeps in its own folder, or nil when it has none there:
    /// the project is built around a video kept elsewhere, the file is gone, or there is no
    /// such project. Without readable metadata only an unambiguous conventional name is used.
    func screenRecordingURL(id: String) -> URL? {
        guard Self.isValidProjectID(id) else { return nil }
        return withLock {
            let directory = projectDirectoryUnchecked(for: id)
            return recoveryRecording(in: directory, project: try? loadUnlocked(id: id))
        }
    }

    private func recoveryRecording(in directory: URL, project: StudioProject?) -> URL? {
        guard (try? directory.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink) == false else { return nil }
        let names: [String]
        if let source = project?.sources.screen {
            guard !source.external, StudioJSON.isPlainFileName(source.file) else { return nil }
            names = [source.file]
        } else {
            names = ["screen.mp4", "screen.mov"]
        }
        let files = names.map { directory.appendingPathComponent($0) }.filter {
            ["mp4", "mov"].contains($0.pathExtension.lowercased()) && (try? isPlainFile($0)) == true
        }
        return files.count == 1 ? files[0] : nil
    }

    func storageSummary() throws -> StudioStorageSummary {
        StudioStorageSummary(listing: try listLibraryProjects())
    }

    @discardableResult
    func recordExport(id: String, path: String) throws -> StudioProject {
        try withLock {
            var targetProject = try loadUnlocked(id: id)
            let normalized = normalizedPath(path)
            for summary in try listSummariesUnlocked() {
                guard summary.id != id else { continue }
                var project = try loadUnlocked(id: summary.id)
                let oldCount = project.exports.count
                project.exports.removeAll { normalizedPath($0.path) == normalized }
                if project.exports.count != oldCount {
                    _ = try saveUnlocked(project, updatingModifiedAt: true)
                }
            }

            targetProject.exports.removeAll { normalizedPath($0.path) == normalized }
            targetProject.exports.append(StudioExport(
                path: path,
                exportedAt: now(),
                bytes: fileSize(of: URL(fileURLWithPath: path).standardizedFileURL)
            ))
            return try saveUnlocked(targetProject, updatingModifiedAt: true)
        }
    }

    func findProjectID(exportedPath: String) throws -> String? {
        try withLock {
            let needle = normalizedPath(exportedPath)
            for summary in try listSummariesUnlocked() {
                let project = try loadUnlocked(id: summary.id)
                if project.exports.contains(where: { normalizedPath($0.path) == needle }) {
                    return project.id
                }
            }
            return nil
        }
    }

    /// Every exported video the store knows about, keyed by `exportKey(forPath:)`, with the id of
    /// the project it came from. Use this instead of `findProjectID` when checking many videos.
    func exportedPathIndex() throws -> [String: String] {
        try withLock {
            var index: [String: String] = [:]
            for summary in try listSummariesUnlocked() {
                guard let project = try? loadUnlocked(id: summary.id) else { continue }
                for export in project.exports {
                    index[normalizedPath(export.path)] = project.id
                }
            }
            return index
        }
    }

    /// The form of a path that export links are compared in.
    static func exportKey(forPath path: String) -> String {
        URL(fileURLWithPath: path).standardizedFileURL.path.lowercased()
    }

    @discardableResult
    func updateExportPath(from oldPath: String, to newPath: String) throws -> Bool {
        try withLock {
            let oldNeedle = normalizedPath(oldPath)
            let newNeedle = normalizedPath(newPath)
            let movedIdentity = try? videoSourceIdentity(at: URL(fileURLWithPath: newPath))
            var changed = false
            for summary in try listSummariesUnlocked() {
                var project = try loadUnlocked(id: summary.id)
                var movedSource = project.sources.screen.external
                    && normalizedPath(project.sources.screen.file) == oldNeedle
                if var identity = sourceIdentity(for: project), identity.path == oldNeedle {
                    identity.path = newNeedle
                    if let movedIdentity, identity.matches(movedIdentity) {
                        try saveSourceIdentity(movedIdentity, for: project)
                        changed = true
                    } else {
                        // The file that moved was a replacement, not this draft's source.
                        movedSource = false
                    }
                }
                if movedSource {
                    project.sources.screen.file = newPath
                }
                var matchedExport: StudioExport?
                var exports: [StudioExport] = []
                for export in project.exports {
                    let normalized = normalizedPath(export.path)
                    if normalized == oldNeedle {
                        matchedExport = StudioExport(
                            path: newPath,
                            exportedAt: export.exportedAt,
                            bytes: export.bytes,
                            extra: export.extra
                        )
                    } else if normalized != newNeedle {
                        exports.append(export)
                    }
                }
                if let matchedExport {
                    exports.append(matchedExport)
                    project.exports = exports
                    _ = try saveUnlocked(project, updatingModifiedAt: true)
                    changed = true
                } else if movedSource || exports.count != project.exports.count {
                    project.exports = exports
                    _ = try saveUnlocked(project, updatingModifiedAt: true)
                    changed = true
                }
            }
            return changed
        }
    }

    @discardableResult
    func removeExportPath(_ path: String) throws -> Bool {
        try withLock {
            let needle = normalizedPath(path)
            var changed = false
            for summary in try listSummariesUnlocked() {
                var project = try loadUnlocked(id: summary.id)
                let oldCount = project.exports.count
                project.exports.removeAll { normalizedPath($0.path) == needle }
                if project.exports.count != oldCount {
                    _ = try saveUnlocked(project, updatingModifiedAt: true)
                    changed = true
                }
            }
            return changed
        }
    }

    /// Preparation can copy a large video off the main thread. Nothing becomes a project until
    /// commit, where the caller can check its current authorization without an intervening await.
    final class PreparedFlatVideo: @unchecked Sendable {
        fileprivate let request: StudioFlatProjectRequest
        fileprivate let source: StudioVideoSourceIdentity?
        fileprivate let staging: URL?
        fileprivate var stagedIdentity: StudioVideoSourceIdentity?
        private let discard: () -> Void

        fileprivate init(_ request: StudioFlatProjectRequest, source: StudioVideoSourceIdentity?,
                         staging: URL? = nil, discard: @escaping () -> Void = {}) {
            self.request = request
            self.source = source
            self.staging = staging
            self.discard = discard
        }

        deinit { discard() }
    }

    func prepareFlatVideo(request: StudioFlatProjectRequest, forTrimmer: Bool = false) throws -> PreparedFlatVideo {
        _ = try StudioJSON.requirePositive(request.width, "sources.screen.width")
        _ = try StudioJSON.requirePositive(request.height, "sources.screen.height")
        _ = try StudioJSON.requireNonNegative(request.duration, "sources.screen.duration")
        let source = try importIdentity(for: request)
        guard request.copyVideo else { return PreparedFlatVideo(request, source: source) }
        guard let source else { throw CocoaError(.fileReadUnknown) }
        let staging = try beginRecording()
        beginUse(id: staging.id)
        let prepared = PreparedFlatVideo(request, source: source, staging: staging.projectDirectory) {
            try? self.fileManager.removeItem(at: staging.projectDirectory)
            self.endUse(id: staging.id)
        }
        let file = staging.projectDirectory.appendingPathComponent(Self.copiedScreenFileName(for: request.videoURL))
        if forTrimmer {
            try copyAuthorizedFile(request.videoURL.resolvingSymlinksInPath(), to: file, version: source)
            prepared.stagedIdentity = try videoSourceIdentity(at: file)
        } else {
            try fileManager.copyItem(at: request.videoURL.resolvingSymlinksInPath(), to: file)
        }
        guard try isPlainFile(file), try videoSourceIdentity(at: request.videoURL) == source else {
            throw CocoaError(.fileReadUnknown)
        }
        return prepared
    }

    func getOrCreateFlatProject(
        request: StudioFlatProjectRequest,
        validateAccess: () throws -> Void = {}
    ) throws -> StudioProject {
        try validateAccess()
        if let owned = try existingOwnedFlatVideo(request: request, validateAccess: validateAccess) { return owned }
        return try commitFlatVideo(prepareFlatVideo(request: request), validateAccess: validateAccess)
    }

    func existingOwnedFlatVideo(request: StudioFlatProjectRequest, preferredID: String? = nil,
                                validateAccess: () throws -> Void) throws -> StudioProject? {
        guard request.copyVideo else { return nil }
        return try withLock {
            let source = try importIdentity(for: request)
            let match = try flatProjectUnlocked(request: request, source: source, preferredID: preferredID)
            if let source, try videoSourceIdentity(at: request.videoURL) != source {
                throw CocoaError(.fileReadUnknown)
            }
            try validateAccess()
            return match?.sources.screen.external == false ? match : nil
        }
    }

    func commitFlatVideo(_ prepared: PreparedFlatVideo, preferredID: String? = nil,
                         validateAccess: () throws -> Void) throws -> StudioProject {
        defer { withExtendedLifetime(prepared) {} } // Discard staging only after releasing the store lock.
        let request = prepared.request
        let source = prepared.source
        let screenFile = request.copyVideo ? Self.copiedScreenFileName(for: request.videoURL) : request.videoURL.path
        return try withLock {
            try validateAccess()
            let existing = try flatProjectUnlocked(request: request, source: source, preferredID: preferredID)
            if let source, try videoSourceIdentity(at: request.videoURL) != source {
                throw CocoaError(.fileReadUnknown)
            }
            try validateAccess()
            if let existing {
                if request.copyVideo && existing.sources.screen.external {
                    // Re-read under this lock, not from preparation: even an editor opened or
                    // changed during the copy must keep its identity, edits and bookkeeping.
                    guard let staging = prepared.staging, let source else { throw CocoaError(.fileReadUnknown) }
                    var promoted = existing
                    let directory = projectDirectoryUnchecked(for: existing.id)
                    let file = directory.appendingPathComponent(screenFile)
                    guard !ownedFiles(existing).contains(where: { $0.caseInsensitiveCompare(screenFile) == .orderedSame })
                    else { throw StudioProjectFolderError.destinationExists }
                    try fileManager.moveItem(at: staging.appendingPathComponent(screenFile), to: file)
                    do {
                        try saveSourceIdentity(source, for: existing)
                        promoted.sources.screen.external = false
                        promoted.sources.screen.file = screenFile
                        return try saveUnlocked(promoted, updatingModifiedAt: false)
                    } catch {
                        try? fileManager.removeItem(at: file)
                        throw error
                    }
                }
                if existing.sources.screen.external, let source, sourceIdentity(for: existing) == nil {
                    try saveSourceIdentity(source, for: existing)
                }
                return existing
            }

            let project = makeFlatProject(request, screenFile: screenFile)
            return try publishFlatProjectUnlocked(project, staging: prepared.staging, receipt: source)
        }
    }

    private func makeFlatProject(_ request: StudioFlatProjectRequest, screenFile: String) -> StudioProject {
        let date = now()
        return StudioProject(
            id: UUID().uuidString.lowercased(),
            name: request.name.isEmpty ? request.videoURL.deletingPathExtension().lastPathComponent : request.name,
            createdAt: date,
            modifiedAt: date,
            lastOpenedAt: date,
            app: StudioAppInfo(platform: "macos", version: request.appVersion),
            sources: StudioSources(
                screen: StudioScreenSource(
                    file: screenFile,
                    width: request.width,
                    height: request.height,
                    frameRate: request.frameRate,
                    duration: request.duration,
                    external: !request.copyVideo
                ),
                camera: nil,
                events: nil
            ),
            canvas: StudioCanvas(size: .fullHD),
            scenes: [StudioScene(start: 0, layout: .screen)]
        )
    }

    private func publishFlatProjectUnlocked(
        _ project: StudioProject, staging: URL?, receipt: StudioVideoSourceIdentity?
    ) throws -> StudioProject {
        let directory = projectDirectoryUnchecked(for: project.id)
        if let staging {
            try fileManager.moveItem(at: staging, to: directory)
        } else {
            try fileManager.createDirectory(at: directory, withIntermediateDirectories: true)
        }
        do {
            if let receipt { try saveSourceIdentity(receipt, for: project) }
            return try saveUnlocked(project, updatingModifiedAt: false)
        } catch {
            try? fileManager.removeItem(at: directory)
            throw error
        }
    }

    func trimmerMatch(request: StudioFlatProjectRequest, preferredID: String? = nil) throws -> StudioProject? {
        try withLock {
            let source = try importIdentity(for: request)
            return try flatProjectUnlocked(request: request, source: source, preferredID: preferredID, includingExports: true)
        }
    }

    /// A match only authorizes a separate, owned copy. Never promote or edit the matching project.
    /// Nil means that the user must choose again because the match changed during preparation.
    func commitTrimmerDraft(
        _ prepared: PreparedFlatVideo, handoff: StudioTrimmerHandoff, useSelectedSpeed: Bool,
        expectedMatchID: String?, preferredID: String? = nil
    ) throws -> StudioTrimmerDraft? {
        defer { withExtendedLifetime(prepared) {} }
        let request = prepared.request
        let separate = expectedMatchID != nil || !handoff.plan.sourceIsSaved
        guard let source = prepared.source, source == handoff.source, request.videoURL == handoff.url,
              request.identityBeforeReadingMetadata == source, !separate || request.copyVideo,
              request.frameRate.isFinite, request.frameRate > 0, request.duration.isFinite,
              abs(request.duration - handoff.plan.duration) <= VideoTrimRange.tolerance else {
            throw CocoaError(.fileReadUnknown)
        }
        guard !useSelectedSpeed || handoff.canKeepSpeed else {
            throw StudioEditorInputError("This selection is too short for Studio at the selected speed.")
        }
        return try withLock {
            let match = try flatProjectUnlocked(request: request, source: source, preferredID: preferredID, includingExports: true)
            guard try videoSourceIdentity(at: request.videoURL) == source else { throw CocoaError(.fileReadUnknown) }
            guard match?.id == expectedMatchID else { return nil }

            let file = request.copyVideo ? Self.copiedScreenFileName(for: request.videoURL) : request.videoURL.path
            var project = makeFlatProject(request, screenFile: file)
            var media = source
            if request.copyVideo {
                guard let staged = prepared.staging?.appendingPathComponent(file),
                      let identity = prepared.stagedIdentity, try isPlainFile(staged),
                      try videoSourceIdentity(at: staged) == identity, identity.size == source.size else {
                    throw CocoaError(.fileReadUnknown)
                }
                media = identity
                media.path = normalizedPath(projectDirectoryUnchecked(for: project.id).appendingPathComponent(file).path)
            }
            if !handoff.plan.sourceIsSaved {
                project.name = "Recording \(project.createdAt.formatted(date: .abbreviated, time: .standard))"
            } else if separate {
                project.name += " (Studio copy \(project.id.prefix(8)))"
            }
            project.sources.extra["mediaKind"] = .string("flatVideo")
            project.sources.screen.duration = handoff.plan.duration
            let moments = RecordingMoments.playable(
                handoff.moments, videoEnd: project.sources.screen.duration, frame: 1 / project.sources.screen.frameRate
            )
            project.sources.screen.moments = moments.isEmpty ? nil : moments
            project.edits = handoff.edits(useSelectedSpeed: useSelectedSpeed)
            project.audio.muted = handoff.plan.removesAudio
            try Task.checkCancellation()
            let saved = try publishFlatProjectUnlocked(project, staging: prepared.staging, receipt: separate ? nil : source)
            return StudioTrimmerDraft(project: saved, media: media, source: source, requestedSpeed: handoff.plan.speed)
        }
    }

    private func importIdentity(for request: StudioFlatProjectRequest) throws -> StudioVideoSourceIdentity? {
        // Offline reference-only requests historically match by path. UI opens always have a
        // version from before AVFoundation read dimensions/duration; never use those for a replacement.
        if !request.copyVideo && request.identityBeforeReadingMetadata == nil {
            return try? videoSourceIdentity(at: request.videoURL)
        }
        let current = try videoSourceIdentity(at: request.videoURL)
        if let expected = request.identityBeforeReadingMetadata, current != expected { throw CocoaError(.fileReadUnknown) }
        return current
    }

    func videoSourceIdentity(at url: URL) throws -> StudioVideoSourceIdentity {
        let attributes = try fileManager.attributesOfItem(atPath: url.resolvingSymlinksInPath().path)
        guard attributes[.type] as? FileAttributeType == .typeRegular,
              let size = attributes[.size] as? NSNumber,
              let modifiedAt = attributes[.modificationDate] as? Date else {
            throw CocoaError(.fileReadUnknown)
        }
        return StudioVideoSourceIdentity(path: normalizedPath(url.path), size: size.uint64Value, modifiedAt: modifiedAt,
                                         volume: (attributes[.systemNumber] as? NSNumber)?.uint64Value,
                                         fileNumber: (attributes[.systemFileNumber] as? NSNumber)?.uint64Value)
    }

    private static let sourceRecord = "imported-video-source.json"

    private func sourceIdentity(for project: StudioProject) -> StudioVideoSourceIdentity? {
        guard !ownedFiles(project).contains(where: { $0.caseInsensitiveCompare(Self.sourceRecord) == .orderedSame })
        else { return nil }
        let url = projectDirectoryUnchecked(for: project.id).appendingPathComponent(Self.sourceRecord)
        guard (try? isPlainFile(url)) == true, let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONDecoder().decode(StudioVideoSourceIdentity.self, from: data)
    }

    private func saveSourceIdentity(_ source: StudioVideoSourceIdentity, for project: StudioProject) throws {
        let url = projectDirectoryUnchecked(for: project.id).appendingPathComponent(Self.sourceRecord)
        try JSONEncoder().encode(source).write(to: url, options: .atomic)
    }

    private func flatProjectUnlocked(request: StudioFlatProjectRequest, source: StudioVideoSourceIdentity?,
                                     preferredID: String?, includingExports: Bool = false) throws -> StudioProject? {
        guard fileManager.fileExists(atPath: rootURL.path) else { return nil }
        let needle = normalizedPath(request.videoURL.path)
        var best: StudioProject?
        var bestRank = -1
        // Matching never needs a recursive size calculation or export checks. In particular,
        // the final authorization/identity check runs on the editor's actor.
        let directories = try fileManager.contentsOfDirectory(at: rootURL, includingPropertiesForKeys: [.isSymbolicLinkKey],
                                                              options: [.skipsHiddenFiles])
        for directory in directories.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
            let id = directory.lastPathComponent
            guard Self.isValidProjectID(id), (try? directory.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink) == false,
                  let project = try? loadUnlocked(id: id) else { continue }
            if includingExports, project.exports.contains(where: { normalizedPath($0.path) == needle }) {
                return project
            }
            let screen = project.sources.screen
            guard !ownedFiles(project).contains(where: { $0.caseInsensitiveCompare(Self.sourceRecord) == .orderedSame })
            else { continue }
            if !screen.external {
                // A portable copy imported as its own project has no local import receipt.
                guard let source, screen.file == Self.copiedScreenFileName(for: request.videoURL),
                      sourceIdentity(for: project)?.matches(source) == true,
                      (try? isPlainFile(directory.appendingPathComponent(screen.file))) == true else { continue }
            } else if normalizedPath(screen.file) == needle {
                if let source {
                    if let recorded = sourceIdentity(for: project) {
                        guard recorded.matches(source) else { continue }
                    } else {
                        // Pre-identity references: never attach obviously different footage or
                        // reinterpret a damaged receipt as permission to match by path alone.
                        let record = projectDirectoryUnchecked(for: project.id).appendingPathComponent(Self.sourceRecord)
                        guard !fileManager.fileExists(atPath: record.path),
                              screen.width == request.width, screen.height == request.height,
                              abs(screen.duration - request.duration) < 0.001,
                              source.modifiedAt < project.createdAt.addingTimeInterval(1) else { continue }
                    }
                }
            } else {
                continue
            }
            // Legacy installations can have two separately edited drafts. Never merge them.
            // Keep the frontmost matching session, then any open match; otherwise prefer a
            // verified copy over a reference. Sorted IDs break ties deterministically.
            let rank = (project.id == preferredID ? 4 : 0) + (idsInUse.contains(project.id) ? 2 : 0)
                + (screen.external ? 0 : 1)
            if rank > bestRank {
                best = project
                bestRank = rank
            }
        }
        return best
    }

    // MARK: - Timeline media

    func prepareTimelineBase(destination: StudioProject, expectedVideo: StudioVideoSourceIdentity? = nil) async throws -> StudioPreparedTimelineBase {
        let (base, finish) = try await stageTimelineEdit(destination, expectedVideo: expectedVideo) { base, _ in base }
        return StudioPreparedTimelineBase(base: base, finish: finish)
    }

    func prepareNarration(destination: StudioProject, url: URL, name: String, start: Double) async throws -> StudioPreparedTimelineBase {
        try await prepareAudio(destination: destination, url: url, kind: "spoken recording") { base, source in
            try StudioTimelineSound.add(base, source: source, name: name, start: start)
        }
    }

    /// Imports music at `start`, or, given `replacing`, in place of that music clip's file.
    func prepareMusic(destination: StudioProject, url: URL, name: String, start: Double,
                      replacing clipID: String? = nil) async throws -> StudioPreparedTimelineBase {
        try await prepareAudio(destination: destination, url: url, kind: "music file") { base, source in
            if let clipID { return try StudioTimelineSound.replaceMusic(base, clipID: clipID, source: source, name: name) }
            return try StudioTimelineSound.addMusic(base, source: source, name: name, start: start)
        }
    }

    private func prepareAudio(destination: StudioProject, url: URL, kind: String,
                              apply: (StudioProject, StudioAudioSource) throws -> StudioProject) async throws -> StudioPreparedTimelineBase {
        let (updated, finish) = try await stageTimelineEdit(destination) { base, staging in
            guard try self.isPlainFile(url) else { throw StudioProjectFolderError.missingFile(url.lastPathComponent) }
            let identity = try self.videoSourceIdentity(at: url)
            let source = try await StudioNarrationMedia.copy(from: url, into: staging, kind: kind)
            guard try self.videoSourceIdentity(at: url) == identity else {
                throw StudioProjectError.invalidProject("The selected \(kind) changed while Studio was reading it.")
            }
            return try apply(base, source)
        }
        return StudioPreparedTimelineBase(base: updated, finish: finish)
    }

    /// Copies an image or a video into `destination` for an annotation, as the editor's Image and Video
    /// tools do, once `url` still is the file `expected` describes. A legacy project gets its timeline
    /// first. An image the project already holds under the same content name is shared, not copied again.
    func prepareAnnotationMedia(destination: StudioProject, url: URL, kind: StudioOverlaySource.Kind,
                                expected: StudioVideoSourceIdentity) async throws -> StudioPreparedAnnotationMedia {
        let directory = try paths(for: destination).projectDirectory
        let ((base, source), finish) = try await stageTimelineEdit(destination) { base, staging in
            func unchanged() throws {
                guard try self.isPlainFile(url), try self.videoSourceIdentity(at: url) == expected else {
                    throw StudioProjectFolderError.staleEdit
                }
            }
            try unchanged()
            let source: StudioOverlaySource
            switch kind {
            case .video:
                source = try await StudioAnnotationVideoImporter.importVideo(from: url, into: staging)
            case .image:
                source = try StudioAnnotationImageImporter.importImage(from: url, into: staging)
                let held = directory.appendingPathComponent(source.file)
                if self.fileManager.fileExists(atPath: held.path) {
                    let staged = staging.appendingPathComponent(source.file)
                    guard try self.isPlainFile(held),
                          try Data(contentsOf: held, options: .mappedIfSafe) == Data(contentsOf: staged, options: .mappedIfSafe) else {
                        throw StudioProjectError.invalidProject("The image could not be safely copied into the Studio project.")
                    }
                    try self.fileManager.removeItem(at: staged)
                }
            }
            try unchanged()
            return (base, source)
        }
        return StudioPreparedAnnotationMedia(base: base, source: source, finish: finish)
    }

    /// `destination` and `recording` are editor snapshots, not necessarily what's on disk.
    /// Passing a linked single-recording project imports its layers, never its rendered export.
    func prepareTimelineImport(destination: StudioProject, videoURL: URL, recording: StudioProject? = nil,
                               expectedVideo: StudioVideoSourceIdentity? = nil, isRecordedTake: Bool = false)
        async throws -> StudioPreparedTimelineImport {
        let ((base, source, clip), finish) = try await stageTimelineEdit(destination, recordingID: recording?.id) { base, staging in
            var (source, clip, images) = try await self.stageTimelineSource(videoURL: videoURL, recording: recording,
                                                                            destination: base, staging: staging, expected: expectedVideo)
            // Only a take recorded for this project is linked back to its draft, never a Library or file import.
            if isRecordedTake, let recording { source.takeProjectID = recording.id }
            _ = try StudioTimelineMap(timeline: StudioTimeline(clips: [clip]), sources: [source])
            var base = base
            if !images.isEmpty {
                // The registry is the project's, and an image or a video makes the project version 4.
                base.overlaySources = (base.overlaySources ?? []) + images
                base.schemaVersion = max(StudioOverlaySource.minimumSchemaVersion, base.schemaVersion)
            }
            return (base, source, clip)
        }
        return StudioPreparedTimelineImport(base: base, source: source, clip: clip, finish: finish)
    }

    private func stageTimelineEdit<T>(_ destination: StudioProject, recordingID: String? = nil, expectedVideo: StudioVideoSourceIdentity? = nil,
                                      prepare: (StudioProject, URL) async throws -> T) async throws -> (T, (Bool) -> Void) {
        try Task.checkCancellation()
        let token = UUID()
        withLock { timelineImportUses[token] = Set([destination.id, recordingID].compactMap { $0 }) }
        var handedOff = false
        defer { if !handedOff { withLock { timelineImportUses[token] = nil } } }
        let directory = try paths(for: destination).projectDirectory
        guard try directory.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink == false,
              try isPlainFile(directory.appendingPathComponent("project.json")) else {
            throw StudioProjectFolderError.notAProjectFile
        }
        let staging = directory.appendingPathComponent(".import-\(UUID().uuidString)", isDirectory: true)
        try fileManager.createDirectory(at: staging, withIntermediateDirectories: false)
        defer { try? fileManager.removeItem(at: staging) }

        let base = try await upgradedTimelineBase(destination, staging: staging, expectedVideo: expectedVideo)
        guard let timeline = base.timeline, let registry = base.mediaSources else { throw StudioProjectFolderError.notAProjectFile }
        // A plan with nothing recorded yet has an empty timeline to add its first take to.
        if !base.isPlanOnly { _ = try StudioTimelineMap(timeline: timeline, sources: registry) }
        _ = try folderAssets(for: base, in: directory, staging: staging)
        let value = try await prepare(base, staging)
        let names = try fileManager.contentsOfDirectory(atPath: staging.path)
        let versions = try withLock {
            try Task.checkCancellation()
            var installed: [URL] = []
            do {
                for name in names {
                    let file = directory.appendingPathComponent(name)
                    try fileManager.moveItem(at: staging.appendingPathComponent(name), to: file)
                    installed.append(file)
                }
                try Task.checkCancellation()
                return try installed.map { ($0, try videoSourceIdentity(at: $0)) }
            } catch {
                for file in installed { try? fileManager.removeItem(at: file) }
                throw error
            }
        }
        handedOff = true
        return (value, { rollback in
            self.withLock {
                defer { self.timelineImportUses[token] = nil }
                // Be conservative if a newer manifest already adopted a file or is unreadable.
                guard rollback, !versions.isEmpty, let current = try? self.loadUnlocked(id: destination.id) else { return }
                let inUse = Set(self.ownedFiles(current).map { $0.lowercased() })
                for (file, version) in versions where !inUse.contains(file.lastPathComponent.lowercased()) {
                    guard (try? self.isPlainFile(file)) == true, (try? self.videoSourceIdentity(at: file)) == version else { continue }
                    try? self.fileManager.removeItem(at: file)
                }
            }
        })
    }

    private func upgradedTimelineBase(_ destination: StudioProject, staging: URL, expectedVideo: StudioVideoSourceIdentity?) async throws -> StudioProject {
        var base = StudioTimelineEditing.timelineProject(from: destination)
        if destination.schemaVersion == 1 {
            let flat = isKnownFlat(destination)
            var sources = destination.sources
            if flat {
                let original = try paths(for: destination).screenURL
                if sources.screen.external {
                    let recorded = sourceIdentity(for: destination)
                    if let recorded, let expectedVideo, !recorded.matches(expectedVideo) {
                        throw StudioProjectFolderError.staleEdit
                    }
                    sources.screen = try await stageScreen(original, in: staging, metadata: sources.screen, flat: true,
                                                           expected: expectedVideo ?? recorded)
                } else {
                    guard (try? isPlainFile(original)) == true else { throw StudioProjectFolderError.missingFile(sources.screen.file) }
                    sources.screen = try await Self.measuredScreen(at: original, metadata: sources.screen, flat: true)
                }
                sources.camera = nil
                sources.events = nil
                sources.extra["mediaKind"] = .string("flatVideo")
                base.timeline?.clips[0].sourceEnd = sources.screen.duration
            } else {
                sources.events = try eventsName(in: destination)
            }
            base.sources = sources
            // V1 used display dimensions as its canvas anchor. The registry needs coded
            // dimensions and rotation, but conversion (and undo back to v1) must not resize it.
            base.sources.screen = destination.sources.screen
            base.sources.screen.file = sources.screen.file
            base.sources.screen.external = false
            base.mediaSources?[0].sources = sources
            base.mediaSources?[0].kind = flat ? .flatVideo : .nativeRecording
        }
        return base
    }

    private func stageTimelineSource(videoURL: URL, recording: StudioProject?, destination: StudioProject, staging: URL,
                                     expected: StudioVideoSourceIdentity?)
        async throws -> (StudioMediaSource, StudioTimelineClip, [StudioOverlaySource]) {
        let sourceID = UUID().uuidString.lowercased()
        let clipID = UUID().uuidString.lowercased()
        var source: StudioMediaSource
        var clip: StudioTimelineClip
        var images: [StudioOverlaySource] = []
        if let manifest = recording {
            guard let recording = StudioTimelineEditing.singleRecording(from: manifest) else {
                throw StudioProjectError.invalidProject("Choose a single recording or import its exported video instead.")
            }
            let paths = try paths(for: recording)
            let flat = isKnownFlat(manifest)
            guard try paths.projectDirectory.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink == false else {
                throw StudioProjectFolderError.notAProjectFile
            }
            var sources = recording.sources
            sources.screen = try await stageScreen(paths.screenURL, in: staging, metadata: sources.screen, flat: flat,
                                                   expected: sources.screen.external ? sourceIdentity(for: recording) : nil)
            sources.camera = nil
            sources.events = nil
            if !flat, var camera = recording.sources.camera, let url = paths.cameraURL {
                let file = try stageFile(url, in: staging)
                let measured = try await Self.probeVideo(at: file)
                camera.file = file.lastPathComponent
                camera.width = measured.width
                camera.height = measured.height
                camera.duration = measured.duration
                sources.camera = camera
            }
            if !flat, let name = manifest.schemaVersion == 1 ? try eventsName(in: recording) : recording.sources.events {
                let file = try stageFile(paths.projectDirectory.appendingPathComponent(name), in: staging)
                _ = try StudioJSON.makeDecoder().decode(StudioEvents.self, from: Data(contentsOf: file))
                sources.events = file.lastPathComponent
            }
            source = StudioMediaSource(id: sourceID, kind: flat ? .flatVideo : .nativeRecording, sources: sources)
            if let image = validBackgroundImage(recording.canvas.background.image) {
                let file = try stageFile(paths.projectDirectory.appendingPathComponent(image), in: staging)
                guard let imageSource = CGImageSourceCreateWithURL(file as CFURL, nil),
                      CGImageSourceCreateThumbnailAtIndex(imageSource, 0, [
                        kCGImageSourceCreateThumbnailFromImageAlways: true,
                        kCGImageSourceThumbnailMaxPixelSize: 16
                      ] as CFDictionary) != nil else {
                    throw StudioProjectError.invalidProject("The recording's background image could not be read.")
                }
                // The canvas is project-wide. Keep the recording's referenced image without
                // replacing the destination's canvas or changing its preview at a cut.
                source.extra[Self.recordingBackgroundImage] = .string(file.lastPathComponent)
            }
            var snapshot = recording
            snapshot.sources = sources
            // Snapshot every v1 clip-local layer with the same conversion used for the first clip.
            guard var converted = StudioTimelineEditing.timelineProject(from: snapshot).timeline?.clips.first else {
                throw StudioProjectFolderError.notAProjectFile
            }
            converted.id = clipID
            converted.sourceId = sourceID
            if let overlays = converted.overlays {
                let staged = try stageOverlayMedia(overlays, of: recording, from: paths.projectDirectory, in: staging)
                converted.overlays = staged.overlays
                images = staged.images
            }
            clip = converted
        } else {
            let screen = try await stageScreen(videoURL, in: staging, metadata: nil, flat: true, expected: expected)
            source = StudioMediaSource(id: sourceID, kind: .flatVideo, sources: StudioSources(screen: screen))
            var style = destination.screen
            style.crop = nil
            clip = StudioTimelineClip(id: clipID, sourceId: sourceID, name: videoURL.deletingPathExtension().lastPathComponent,
                                      sourceStart: 0, sourceEnd: screen.duration, screen: style,
                                      scenes: [StudioScene(layout: .screen)], zooms: [], audio: StudioAudio(),
                                      overlays: StudioOverlays(branding: destination.overlays.branding), captions: StudioCaptions())
        }

        return (source, clip, images)
    }

    /// Copies the images and videos a recording's annotations name, under new IDs so the same
    /// recording can be added twice, and points the annotations at the copies.
    private func stageOverlayMedia(_ overlays: StudioOverlays, of recording: StudioProject, from directory: URL,
                                   in staging: URL) throws -> (overlays: StudioOverlays, images: [StudioOverlaySource]) {
        var copies: [String: StudioOverlaySource] = [:]
        var images: [StudioOverlaySource] = []
        var updated = overlays
        for index in updated.annotations.indices where StudioAnnotationKind.isMedia(updated.annotations[index].kind) {
            let id = updated.annotations[index].mediaSourceId ?? ""
            if copies[id] == nil {
                guard let registered = recording.overlaySources?.first(where: { $0.id == id }) else {
                    throw StudioProjectError.invalidProject("Image and video annotations must reference a registered overlay source.")
                }
                let file = try stageFile(directory.appendingPathComponent(registered.file), in: staging)
                var copy = registered
                copy.id = UUID().uuidString.lowercased()
                copy.file = file.lastPathComponent
                copies[id] = copy
                images.append(copy)
            }
            updated.annotations[index].mediaSourceId = copies[id]?.id
        }
        return (updated, images)
    }

    private static let recordingBackgroundImage = "recordingBackgroundImage"

    func isKnownFlat(_ project: StudioProject) -> Bool {
        guard Self.isValidProjectID(project.id), project.schemaVersion == 1 else { return false }
        return project.sources.screen.external || project.sources.extra["mediaKind"] == .string("flatVideo")
            || sourceIdentity(for: project) != nil
    }

    private func eventsName(in project: StudioProject) throws -> String? {
        let paths = try paths(for: project)
        guard fileManager.fileExists(atPath: paths.eventsURL.path) else {
            // Old capture manifests name the optional default file even when there are no events.
            if let name = project.sources.events, name != "events.json" { throw StudioProjectFolderError.missingFile(name) }
            return nil
        }
        return paths.eventsURL.lastPathComponent
    }

    private func stageFile(_ url: URL, in staging: URL, external: Bool = false, expected: StudioVideoSourceIdentity? = nil) throws -> URL {
        try Task.checkCancellation()
        guard url.isFileURL else { throw CocoaError(.fileReadUnsupportedScheme) }
        let input = external ? url.resolvingSymlinksInPath() : url
        guard (try? isPlainFile(input)) == true else { throw StudioProjectFolderError.missingFile(url.lastPathComponent) }
        if !external { try Self.validateAssetName(url.lastPathComponent) }
        let identity = try videoSourceIdentity(at: url)
        if let expected, !expected.matches(identity) { throw CocoaError(.fileReadUnknown) }
        let ext = url.pathExtension.lowercased()
        let safeExtension = ext.count <= 12 && ext.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber) }
            && ext != Self.projectFileExtension
        let output = staging.appendingPathComponent("media-\(UUID().uuidString.lowercased())")
            .appendingPathExtension(safeExtension && !ext.isEmpty ? ext : "bin")
        if expected != nil {
            try copyAuthorizedFile(input, to: output, version: identity)
        } else {
            try fileManager.copyItem(at: input, to: output)
        }
        guard try isPlainFile(output), try videoSourceIdentity(at: url) == identity else { throw CocoaError(.fileReadUnknown) }
        try Task.checkCancellation()
        return output
    }

    /// A path (including a symlink target) can change between preflight and copy. When the
    /// caller authorized a specific Library file, verify and read the same open descriptor.
    private func copyAuthorizedFile(_ input: URL, to output: URL, version: StudioVideoSourceIdentity) throws {
        let fd = Darwin.open(input.path, O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK)
        guard fd >= 0 else { throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno)) }
        let reader = FileHandle(fileDescriptor: fd, closeOnDealloc: true)
        var before = stat()
        guard fstat(fd, &before) == 0, before.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG),
              before.st_ino == version.fileNumber, UInt64(truncatingIfNeeded: before.st_dev) == version.volume,
              before.st_size >= 0, UInt64(before.st_size) == version.size else { throw CocoaError(.fileReadUnknown) }

        // APFS can make a private copy immediately. Across volumes stream in cancellable chunks.
        if fclonefileat(fd, AT_FDCWD, output.path, 0) != 0 {
            let target = Darwin.open(output.path, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0o600)
            guard target >= 0 else { throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno)) }
            let writer = FileHandle(fileDescriptor: target, closeOnDealloc: true)
            while let data = try reader.read(upToCount: 1024 * 1024), !data.isEmpty {
                try Task.checkCancellation()
                try writer.write(contentsOf: data)
            }
            try writer.close()
        }
        var after = stat()
        guard fstat(fd, &after) == 0, after.st_ctimespec.tv_sec == before.st_ctimespec.tv_sec,
              after.st_ctimespec.tv_nsec == before.st_ctimespec.tv_nsec else { throw CocoaError(.fileReadUnknown) }
        try reader.close()
    }

    private func stageScreen(_ input: URL, in staging: URL, metadata: StudioScreenSource?, flat: Bool,
                             expected: StudioVideoSourceIdentity? = nil)
        async throws -> StudioScreenSource {
        let file = try stageFile(input, in: staging, external: metadata?.external ?? true, expected: expected)
        return try await Self.measuredScreen(at: file, metadata: metadata, flat: flat)
    }

    private static func measuredScreen(at file: URL, metadata: StudioScreenSource?, flat: Bool) async throws -> StudioScreenSource {
        var screen = try await probeVideo(at: file)
        screen.audioTracks = metadata?.audioTracks
        screen.moments = metadata?.moments
        screen.extra = metadata?.extra ?? [:]
        // Capture manifests know the recorder's target rate even for a variable-rate screen.
        if !flat, let rate = metadata?.frameRate, rate.isFinite, rate > 0 { screen.frameRate = rate }
        return screen
    }

    private static func probeVideo(at url: URL) async throws -> StudioScreenSource {
        let asset = AVURLAsset(url: url, options: [
            AVURLAssetReferenceRestrictionsKey: AVAssetReferenceRestrictions.forbidAll.rawValue,
            AVURLAssetPreferPreciseDurationAndTimingKey: true
        ])
        let (playable, composable, duration) = try await asset.load(.isPlayable, .isComposable, .duration)
        guard playable, composable, duration.seconds.isFinite, duration.seconds > 0,
              let track = try await asset.loadTracks(withMediaType: .video).first else {
            throw StudioProjectError.invalidProject("Choose a playable video file.")
        }
        let (size, transform, rate) = try await track.load(.naturalSize, .preferredTransform, .nominalFrameRate)
        guard let width = Int(exactly: size.width.rounded()), width > 0,
              let height = Int(exactly: size.height.rounded()), height > 0 else {
            throw StudioProjectError.invalidProject("The video has no usable picture.")
        }
        // A plausible header isn't enough: make sure the local decoder can actually read a frame.
        let generator = AVAssetImageGenerator(asset: asset)
        generator.maximumSize = CGSize(width: 32, height: 32)
        _ = try await generator.image(at: .zero)
        try Task.checkCancellation()
        let angle = (atan2(transform.b, transform.a) * 180 / .pi).rounded()
        return StudioScreenSource(file: url.lastPathComponent, width: width, height: height,
                                  frameRate: rate.isFinite && rate > 0 ? Double(rate) : 30,
                                  duration: duration.seconds, rotationDegrees: (angle + 360).truncatingRemainder(dividingBy: 360))
    }

    func loadEvents(id: String) throws -> StudioEvents {
        try withLock {
            let url = try pathsUnlocked(forID: id).eventsURL
            guard fileManager.fileExists(atPath: url.path) else { return StudioEvents() }
            let data = try Data(contentsOf: url)
            return try StudioJSON.makeDecoder().decode(StudioEvents.self, from: data)
        }
    }

    func saveEvents(_ events: StudioEvents, id: String) throws {
        try withLock {
            let paths = try pathsUnlocked(forID: id)
            try fileManager.createDirectory(at: paths.projectDirectory, withIntermediateDirectories: true)
            let data = try StudioJSON.makeEncoder().encode(events)
            try data.write(to: paths.eventsURL, options: .atomic)
        }
    }

    @discardableResult
    func cleanup(options: StudioCleanupOptions = StudioCleanupOptions(), inUseProjectIDs: Set<String> = []) throws -> [String] {
        try withLock {
            let inUse = Set(inUseProjectIDs.filter(Self.isValidProjectID))
                .union(timelineImportUses.values.flatMap { $0 })
                .union(exportCounts.keys)
            var candidateIDs = StudioCleanupPolicy.plan(
                summaries: try listSummariesUnlocked(),
                currentDate: now(),
                options: options,
                inUseProjectIDs: inUse
            )
            if options.retentionDays > 0 || options.sizeCapBytes > 0 {
                candidateIDs.append(contentsOf: try unfinishedRecordingIDsUnlocked(inUseProjectIDs: inUse))
            }

            var deletedIDs: [String] = []
            for id in candidateIDs where !deletedIDs.contains(id) {
                // Looked at now, with the store locked. The list above was made before the
                // cleanup started, and an editor may have opened the project since.
                guard !idsInUse.contains(id) else { continue }
                do {
                    try deleteUnlocked(id: id)
                    deletedIDs.append(id)
                } catch {
                    continue
                }
            }
            return deletedIDs
        }
    }

    // MARK: - Project Folders

    /// The extension of the file that carries the metadata of a project saved as a folder
    /// (section 14 of the project format).
    static let projectFileExtension = "tinyclips"

    /// A name the folder of a saved project can have: the project's, without what a path cannot
    /// hold, and not one that would hide the folder.
    static func folderName(for name: String) -> String {
        var cleaned = name
            .components(separatedBy: CharacterSet(charactersIn: "/:\\").union(.newlines))
            .joined(separator: "-")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        while cleaned.hasPrefix(".") {
            cleaned.removeFirst()
        }
        return cleaned.isEmpty ? "Tiny Clips Project" : cleaned
    }

    /// The largest `.tinyclips` file that is read. A project's own is a few kilobytes.
    private static let largestProjectFile = 16 << 20

    struct SavedDestination: Codable {
        var file: URL
        var bookmark: Data?
    }

    func savedDestination(id: String) throws -> SavedDestination? {
        let record = try destinationRecordURL(id: id)
        guard fileManager.fileExists(atPath: record.path) else { return nil }
        let destination = try JSONDecoder().decode(SavedDestination.self, from: Data(contentsOf: record))
        guard destination.file.isFileURL,
              destination.file.pathExtension.lowercased() == Self.projectFileExtension else {
            throw CocoaError(.fileReadCorruptFile)
        }
        return destination
    }

    /// Returns whether this is the project's first saved destination, including a first Save As.
    @discardableResult
    func rememberDestination(id: String, file: URL, bookmark: Data? = nil) throws -> Bool {
        guard file.isFileURL, file.pathExtension.lowercased() == Self.projectFileExtension else {
            throw CocoaError(.fileWriteInvalidFileName)
        }
        let record = try destinationRecordURL(id: id)
        let firstSave = !fileManager.fileExists(atPath: record.path)
        try JSONEncoder().encode(SavedDestination(file: file, bookmark: bookmark)).write(to: record, options: .atomic)
        return firstSave
    }

    private func destinationRecordURL(id: String) throws -> URL {
        guard !ownedFiles(try load(id: id)).contains(where: {
            $0.caseInsensitiveCompare("saved-project.json") == .orderedSame
        }) else {
            throw StudioProjectFolderError.destinationExists
        }
        return try paths(forID: id).projectDirectory.appendingPathComponent("saved-project.json")
    }

    private static let linkedSaveLock = NSLock()

    /// The name a video kept elsewhere gets in a saved project folder: `screen`, with the
    /// video's own extension so it opens as the same kind of movie.
    static func copiedScreenFileName(for video: URL) -> String {
        let ext = video.pathExtension.lowercased()
        let plain = !ext.isEmpty && ext.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber) }
        return "screen." + (plain ? ext : "mp4")
    }

    /// One inventory for Save As, linked Save, opening a portable folder, and ownership checks.
    /// Include the entire registry, not just today's clips: another edit can reuse a source.
    private func assetNames(_ project: StudioProject, includeImplicitEvents: Bool = true) -> (required: Set<String>, optional: Set<String>) {
        var required: Set<String> = []
        var optional: Set<String> = ["poster.jpg"]
        // A plan with nothing recorded yet has placeholder root sources that name no file.
        if !project.hasNoRootRecording {
            required.insert(project.sources.screen.file)
            if let events = project.sources.events { optional.insert(events) }
            else if includeImplicitEvents { optional.insert("events.json") }
            if let camera = project.sources.camera { required.insert(camera.file) }
        }
        if let image = validBackgroundImage(project.canvas.background.image) {
            if project.schemaVersion == 1 { optional.insert(image) } else { required.insert(image) }
        }
        for media in project.mediaSources ?? [] {
            required.insert(media.sources.screen.file)
            if let camera = media.sources.camera { required.insert(camera.file) }
            if let events = media.sources.events { required.insert(events) }
            if case .string(let image) = media.extra[Self.recordingBackgroundImage] { required.insert(image) }
        }
        for source in project.timeline?.audioSources ?? [] { required.insert(source.file) }
        for source in project.overlaySources ?? [] { required.insert(source.file) }
        return (required, optional.subtracting(required))
    }

    private func ownedFiles(_ project: StudioProject, includeImplicitEvents: Bool = true) -> Set<String> {
        let (required, optional) = assetNames(project, includeImplicitEvents: includeImplicitEvents)
        return required.union(optional)
    }

    private static func validateAssetName(_ name: String) throws {
        _ = try StudioJSON.requirePlainFileName(name, "project asset")
        guard !name.contains("\0"), name.lowercased() != "project.json",
              name.lowercased() != "saved-project.json", name.lowercased() != Self.sourceRecord,
              (name as NSString).pathExtension.lowercased() != Self.projectFileExtension else {
            throw StudioProjectFolderError.destinationExists
        }
    }

    private func folderAssets(for project: StudioProject, in directory: URL, externalScreen: URL? = nil, staging: URL? = nil)
        throws -> [(source: URL, name: String)] {
        guard !project.sources.screen.external, !(project.mediaSources ?? []).contains(where: { $0.sources.screen.external })
        else { throw StudioProjectFolderError.externalSource }
        let (required, optional) = assetNames(project)
        var result: [(source: URL, name: String)] = []
        var seen = Set<String>()
        for name in required.union(optional).sorted() {
            try Self.validateAssetName(name)
            guard seen.insert(name.lowercased()).inserted else { throw StudioProjectFolderError.destinationExists }
            let url: URL
            if let externalScreen, name == project.sources.screen.file {
                url = externalScreen.resolvingSymlinksInPath()
            } else if let staged = staging?.appendingPathComponent(name), fileManager.fileExists(atPath: staged.path) {
                url = staged
            } else {
                url = directory.appendingPathComponent(name)
            }
            if !fileManager.fileExists(atPath: url.path), !required.contains(name) { continue }
            guard (try? isPlainFile(url)) == true else { throw StudioProjectFolderError.missingFile(name) }
            result.append((url, name))
        }
        return result
    }

    func savedProjectAssets(at file: URL) throws -> [URL] {
        let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: file))
        return ownedFiles(project).filter { StudioJSON.isPlainFileName($0) }
            .map { file.deletingLastPathComponent().appendingPathComponent($0) }
    }

    private func isPlainFile(_ url: URL) throws -> Bool {
        let values = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        return values.isRegularFile == true && values.isSymbolicLink != true
    }

    func updateSavedProject(id: String, projectFile: URL, beforeCommit: (() throws -> Void)? = nil) throws {
        Self.linkedSaveLock.lock()
        defer { Self.linkedSaveLock.unlock() }
        let folder = projectFile.deletingLastPathComponent()
        guard try isPlainFile(projectFile),
              try folder.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink != true else {
            throw StudioProjectFolderError.destinationExists
        }
        let originalData = try Data(contentsOf: projectFile)
        let oldProject = try StudioJSON.makeDecoder().decode(StudioProject.self, from: originalData)
        var owned = ownedFiles(oldProject)
        owned.insert(projectFile.lastPathComponent)
        let staging = folder.appendingPathComponent(".tinyclips-update-\(UUID().uuidString)", isDirectory: true)
        let backups = staging.appendingPathComponent("backups", isDirectory: true)
        var installed: [String] = []
        var moved: [String] = []
        var keepBackup = false
        defer {
            if !keepBackup {
                do { try fileManager.removeItem(at: staging) }
                catch { NSLog("Studio could not remove save staging folder %@: %@", staging.path, error.localizedDescription) }
            }
        }
        do {
            try exportProjectFolder(id: id, to: staging)
            let stagedProject = staging.appendingPathComponent(staging.lastPathComponent).appendingPathExtension(Self.projectFileExtension)
            try fileManager.moveItem(at: stagedProject, to: staging.appendingPathComponent(projectFile.lastPathComponent))
            let names = try fileManager.contentsOfDirectory(atPath: staging.path)
                .filter { $0 != projectFile.lastPathComponent } + [projectFile.lastPathComponent]
            var reusable = Set<String>()
            for name in names {
                let destination = folder.appendingPathComponent(name)
                if fileManager.fileExists(atPath: destination.path) {
                    let plain = try isPlainFile(destination)
                    guard plain else { throw StudioProjectFolderError.destinationExists }
                    if !owned.contains(name) {
                        // Undo can leave an immutable import beside a linked save. Redo may
                        // reference the same bytes again, but must never overwrite this file.
                        guard name.hasPrefix("media-") || StudioBackgroundImageImporter.isContentFileName(name),
                              fileManager.contentsEqual(atPath: destination.path, andPath: staging.appendingPathComponent(name).path)
                        else { throw StudioProjectFolderError.destinationExists }
                        reusable.insert(name)
                    }
                }
            }

            guard try Data(contentsOf: projectFile) == originalData else {
                throw StudioProjectFolderError.destinationExists
            }
            try beforeCommit?()
            try fileManager.createDirectory(at: backups, withIntermediateDirectories: false)
            for name in names {
                let destination = folder.appendingPathComponent(name)
                if reusable.contains(name) {
                    guard try isPlainFile(destination),
                          fileManager.contentsEqual(atPath: destination.path, andPath: staging.appendingPathComponent(name).path)
                    else { throw StudioProjectFolderError.destinationExists }
                    continue
                }
                if owned.contains(name) && fileManager.fileExists(atPath: destination.path) {
                    try fileManager.moveItem(at: destination, to: backups.appendingPathComponent(name))
                    moved.append(name)
                }
                try fileManager.moveItem(at: staging.appendingPathComponent(name), to: destination)
                installed.append(name)
            }
        } catch {
            let failure = error
            do {
                for name in installed.reversed() { try fileManager.removeItem(at: folder.appendingPathComponent(name)) }
                for name in moved.reversed() {
                    try fileManager.moveItem(at: backups.appendingPathComponent(name), to: folder.appendingPathComponent(name))
                }
            } catch {
                keepBackup = true
                throw NSError(domain: "TinyClipsStudioSave", code: 1, userInfo: [
                    NSLocalizedDescriptionKey: "Saving failed and the original files could not all be restored. Backups are in \(backups.path).",
                    NSUnderlyingErrorKey: failure
                ])
            }
            throw failure
        }
    }

    private func canReplaceSavedFolder(_ folder: URL) -> Bool {
        do {
            let file = try projectFile(at: folder)
            let project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: file))
            var allowed = Set(ownedFiles(project).map { $0.lowercased() })
            allowed.formUnion([file.lastPathComponent.lowercased(), ".ds_store", "thumbs.db", "desktop.ini"])
            return try fileManager.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.isRegularFileKey, .isSymbolicLinkKey])
                .allSatisfy { url in
                    try isPlainFile(url) && (allowed.contains(url.lastPathComponent.lowercased()) || url.lastPathComponent.hasPrefix("._"))
                }
        } catch {
            return false
        }
    }

    /// Saves a copy of a project as a folder that can be taken to another computer: the files
    /// the project names, and beside them a `.tinyclips` file named after the folder. That file
    /// is the project as `project.json` has it, without its list of exported videos. The project
    /// in the store is not changed.
    ///
    /// Where `folder` is already there it is replaced only when asked to, and only when it is a
    /// project saved this way before: anything else is left alone and the save is refused. A
    /// folder that is replaced is whole until the new one is, and nothing is left of a new
    /// folder when the copy fails.
    ///
    /// The files are copied after the store's lock is let go, so that an editor saving an edit
    /// does not wait for gigabytes to be copied. They are the recordings, which nothing rewrites.
    func exportProjectFolder(id: String, to folder: URL, replacingSavedProject: Bool = false) throws {
        let (files, data): ([(source: URL, name: String)], Data) = try withLock {
            var project = try loadUnlocked(id: id)
            let paths = try pathsUnlocked(for: project)
            var external: URL?
            // The local import receipt doesn't travel. Keep this v1 recording's provenance
            // when the external flag is cleared, so a later timeline edit doesn't invent layers.
            if isKnownFlat(project) { project.sources.extra["mediaKind"] = .string("flatVideo") }
            if project.sources.screen.external {
                external = paths.screenURL
                project.sources.screen.file = Self.copiedScreenFileName(for: paths.screenURL)
                project.sources.screen.external = false
            }
            let files = try folderAssets(for: project, in: paths.projectDirectory, externalScreen: external)
            // Where a video was exported to is a path on this computer, with its user's name in
            // it, and means nothing on another one.
            project.exports = []
            return (files, try StudioJSON.makeEncoder().encode(project))
        }

        // Filled where it will stay, or beside what it replaces and then put in its place.
        func fill(_ target: URL) throws {
            for file in files {
                let copy = target.appendingPathComponent(file.name)
                try fileManager.copyItem(at: file.source, to: copy)
                guard try isPlainFile(copy) else { throw StudioProjectFolderError.missingFile(file.name) }
            }
            // Written last: a folder with its `.tinyclips` file in it is a whole copy. The file
            // has the name the folder will have.
            let projectFile = target
                .appendingPathComponent(folder.lastPathComponent)
                .appendingPathExtension(Self.projectFileExtension)
            try data.write(to: projectFile, options: .atomic)
        }

        if mkdir(folder.path, 0o777) == 0 {
            do {
                try fill(folder)
            } catch {
                try? fileManager.removeItem(at: folder)
                throw error
            }
            return
        }
        let creationError = errno
        guard creationError == EEXIST else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(creationError))
        }

        guard replacingSavedProject, canReplaceSavedFolder(folder) else {
            throw StudioProjectFolderError.destinationExists
        }
        let scratch = try fileManager.url(
            for: .itemReplacementDirectory,
            in: .userDomainMask,
            appropriateFor: folder,
            create: true
        )
        defer { try? fileManager.removeItem(at: scratch) }
        let replacement = scratch.appendingPathComponent(folder.lastPathComponent, isDirectory: true)
        try fileManager.createDirectory(at: replacement, withIntermediateDirectories: true)
        try fill(replacement)
        _ = try fileManager.replaceItemAt(folder, withItemAt: replacement)
    }

    /// Whether a folder is a project saved by `exportProjectFolder`: a folder with exactly one
    /// `.tinyclips` file in it.
    func isSavedProjectFolder(_ folder: URL) -> Bool {
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: folder.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            return false
        }
        return (try? projectFile(at: folder)) != nil
    }

    /// The `.tinyclips` file that was chosen: itself, or the only one in a folder that was.
    func projectFile(at url: URL) throws -> URL {
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: url.path, isDirectory: &isDirectory) else {
            throw StudioProjectFolderError.notAProjectFile
        }
        guard isDirectory.boolValue else {
            guard url.pathExtension.lowercased() == Self.projectFileExtension else {
                throw StudioProjectFolderError.notAProjectFile
            }
            return url
        }
        let found = try fileManager
            .contentsOfDirectory(at: url, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles])
            .filter { $0.pathExtension.lowercased() == Self.projectFileExtension }
        guard found.count == 1 else { throw StudioProjectFolderError.notAProjectFile }
        return found[0]
    }

    /// Makes a new project in the store from a `.tinyclips` file and the recordings in its
    /// folder, and returns it. The folder is only read. The project gets an id of its own, so
    /// opening the same file twice makes two projects, and it starts as a draft: it has exported
    /// nothing on this computer, whatever its file says.
    func importProjectFolder(projectFile: URL) throws -> StudioProject {
        guard (try? isPlainFile(projectFile)) == true else { throw StudioProjectFolderError.notAProjectFile }
        let size = (try fileManager.attributesOfItem(atPath: projectFile.path)[.size] as? NSNumber)?.intValue ?? 0
        guard size <= Self.largestProjectFile else { throw StudioProjectFolderError.notAProjectFile }
        let data = try Data(contentsOf: projectFile)
        var project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: data)
        let folder = projectFile.deletingLastPathComponent()
        let files = try folderAssets(for: project, in: folder)

        // The new folder has no `project.json` until the files are in it. Cleanup takes such a
        // folder for a recording that is still being made, and leaves it alone for a day.
        let paths = try beginRecording()
        do {
            for file in files {
                let copy = paths.projectDirectory.appendingPathComponent(file.name)
                try fileManager.copyItem(at: file.source, to: copy)
                guard try isPlainFile(copy) else { throw StudioProjectFolderError.missingFile(file.name) }
            }
            project.id = paths.id
            project.exports = []
            let saved = try withLock {
                try saveUnlocked(project, updatingModifiedAt: false)
            }
            try rememberDestination(id: project.id, file: projectFile)
            return saved
        } catch {
            try? fileManager.removeItem(at: paths.projectDirectory)
            throw error
        }
    }

    // MARK: - In Use

    /// Says that an editor has the project open from now on, until `endUse(id:)`. `cleanup`
    /// leaves such a project alone whatever the list it was given says. That list is made on
    /// another thread before the cleanup starts, and reading every project takes a moment: a
    /// project that is opened in that moment is not in the list, and would lose its folder from
    /// under its editor.
    ///
    /// An editor calls this before it reads its project, and reading waits for the same lock
    /// the cleanup holds. So a project that is not in use when the cleanup looks is gone before
    /// an editor can have a file of it open, and the editor says that it cannot be opened.
    func beginUse(id: String) {
        withLock {
            _ = idsInUse.insert(id)
        }
    }

    func endUse(id: String) {
        withLock {
            _ = idsInUse.remove(id)
        }
    }

    final class ExportLease {
        private let release: () -> Void

        fileprivate init(release: @escaping () -> Void) { self.release = release }
        deinit { release() }
    }

    /// Acquire before reading the project. Closing an editor or finishing another render
    /// must not make the sources eligible for removal while this export owns them.
    func acquireExportLease(id: String) -> ExportLease {
        withLock { exportCounts[id, default: 0] += 1 }
        return ExportLease { [self] in
            withLock {
                let count = exportCounts[id, default: 0]
                exportCounts[id] = count > 1 ? count - 1 : nil
            }
        }
    }

    // MARK: - Private

    private func withLock<T>(_ body: () throws -> T) rethrows -> T {
        lock.lock()
        defer { lock.unlock() }
        return try body()
    }

    static func isValidProjectID(_ id: String) -> Bool {
        guard id.count == 36 else { return false }
        for (index, character) in id.enumerated() {
            switch index {
            case 8, 13, 18, 23:
                guard character == "-" else { return false }
            default:
                guard ("0"..."9").contains(character) || ("a"..."f").contains(character) else { return false }
            }
        }
        return true
    }

    private static func validateProjectID(_ id: String) throws {
        guard isValidProjectID(id) else {
            throw StudioProjectError.invalidProject("Invalid project id")
        }
    }

    private func buildDefaultProject(id: String, request: StudioProjectCreationRequest) throws -> StudioProject {
        try Self.validateProjectID(id)
        _ = try StudioJSON.requirePositive(request.screenWidth, "sources.screen.width")
        _ = try StudioJSON.requirePositive(request.screenHeight, "sources.screen.height")
        _ = try StudioJSON.requireNonNegative(request.screenDuration, "sources.screen.duration")
        if let camera = request.camera {
            _ = try StudioJSON.requirePositive(camera.width, "sources.camera.width")
            _ = try StudioJSON.requirePositive(camera.height, "sources.camera.height")
            _ = try StudioJSON.requireNonNegative(camera.duration, "sources.camera.duration")
        }
        let date = now()
        let cameraSource = request.camera.map {
            StudioCameraSource(width: $0.width, height: $0.height, duration: $0.duration, startOffset: $0.startOffset)
        }
        let layout: StudioLayout = cameraSource == nil ? .screen : .bubble
        let cameraStart = max(0, request.camera?.startOffset ?? 0)
        let trimStart = cameraStart < request.screenDuration ? cameraStart : 0
        let eventsURL = try pathsUnlocked(forID: id).eventsURL
        let hasEvents = try fileManager.fileExists(atPath: eventsURL.path) && isPlainFile(eventsURL)

        var canvas = StudioCanvas()
        canvas.size = .fullHD
        // With a camera, what was changed while recording becomes scenes (section 9.1).
        let firstScene = StudioScene(start: 0, layout: layout, bubble: StudioBubble(anchor: request.bubbleAnchor))
        let scenes = cameraSource == nil
            ? [firstScene]
            : StudioCaptureEvents.scenes(
                first: firstScene,
                corners: request.cameraCorners,
                markers: request.layoutMarkers,
                duration: request.screenDuration
            )

        let moments = RecordingMoments.playable(
            request.moments, videoEnd: request.screenDuration, frame: 1 / request.screenFrameRate
        )
        var project = StudioProject(
            id: id,
            name: request.name,
            createdAt: date,
            modifiedAt: date,
            lastOpenedAt: date,
            app: StudioAppInfo(platform: "macos", version: request.appVersion),
            sources: StudioSources(
                screen: StudioScreenSource(
                    width: request.screenWidth,
                    height: request.screenHeight,
                    frameRate: request.screenFrameRate,
                    duration: request.screenDuration,
                    audioTracks: request.screenAudioTracks,
                    moments: moments.isEmpty ? nil : moments
                ),
                camera: cameraSource,
                events: hasEvents ? eventsURL.lastPathComponent : nil
            ),
            canvas: canvas,
            screen: StudioScreenStyle(),
            camera: StudioCameraStyle(),
            scenes: scenes,
            edits: StudioEdits(trimStart: trimStart),
            overlays: StudioOverlays(clicks: request.clickOverlay, branding: request.branding)
        )
        request.style?.apply(to: &project, sections: StudioStyleSection.allSections)
        return project
    }

    private func pathsUnlocked(forID id: String) throws -> StudioProjectPaths {
        try Self.validateProjectID(id)
        let directory = projectDirectoryUnchecked(for: id)
        return StudioProjectPaths(
            id: id,
            projectDirectory: directory,
            projectJSONURL: directory.appendingPathComponent("project.json"),
            screenURL: directory.appendingPathComponent("screen.mp4"),
            cameraURL: directory.appendingPathComponent("camera.mp4"),
            eventsURL: directory.appendingPathComponent("events.json"),
            posterURL: directory.appendingPathComponent("poster.jpg")
        )
    }

    private func pathsUnlocked(for project: StudioProject) throws -> StudioProjectPaths {
        try Self.validateProjectID(project.id)
        let directory = projectDirectoryUnchecked(for: project.id)
        let screenURL: URL
        if project.sources.screen.external {
            screenURL = URL(fileURLWithPath: project.sources.screen.file).standardizedFileURL
        } else {
            let file = try StudioJSON.requirePlainFileName(project.sources.screen.file, "sources.screen.file")
            screenURL = directory.appendingPathComponent(file)
        }
        let cameraURL = try project.sources.camera.map {
            directory.appendingPathComponent(try StudioJSON.requirePlainFileName($0.file, "sources.camera.file"))
        }
        let eventsFile = try StudioJSON.requirePlainFileName(project.sources.events ?? "events.json", "sources.events")
        return StudioProjectPaths(
            id: project.id,
            projectDirectory: directory,
            projectJSONURL: directory.appendingPathComponent("project.json"),
            screenURL: screenURL,
            cameraURL: cameraURL,
            eventsURL: directory.appendingPathComponent(eventsFile),
            posterURL: directory.appendingPathComponent("poster.jpg")
        )
    }

    private func loadUnlocked(id: String) throws -> StudioProject {
        let paths = try pathsUnlocked(forID: id)
        let data = try Data(contentsOf: paths.projectJSONURL)
        var project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: data)
        project.id = id
        return project
    }

    private func saveUnlocked(_ project: StudioProject, updatingModifiedAt: Bool) throws -> StudioProject {
        var projectToSave = project
        try Self.validateProjectID(projectToSave.id)
        if updatingModifiedAt {
            projectToSave.modifiedAt = now()
        }
        let paths = try pathsUnlocked(for: projectToSave)
        try fileManager.createDirectory(at: paths.projectDirectory, withIntermediateDirectories: true)
        let data = try StudioJSON.makeEncoder().encode(projectToSave)
        try data.write(to: paths.projectJSONURL, options: .atomic)
        return projectToSave
    }

    private func listSummariesUnlocked() throws -> [StudioProjectSummary] {
        try listProjectsUnlocked(includingSummaries: true, includingUnreadable: false).summaries
    }

    private func listProjectsUnlocked(includingSummaries: Bool, includingUnreadable: Bool) throws -> StudioProjectListing {
        var listing = StudioProjectListing()
        guard fileManager.fileExists(atPath: rootURL.path) else { return listing }
        let keys: Set<URLResourceKey> = includingUnreadable ? [.isDirectoryKey, .creationDateKey] : [.isDirectoryKey]
        let contents = try fileManager.contentsOfDirectory(
            at: rootURL,
            includingPropertiesForKeys: Array(keys),
            options: [.skipsHiddenFiles]
        )
        var takeIDs: [String: Set<String>] = [:]
        for directory in contents {
            let values = try directory.resourceValues(forKeys: keys)
            let id = directory.lastPathComponent
            guard values.isDirectory == true, Self.isValidProjectID(id) else { continue }
            // A recording that hasn't finished has no manifest and belongs in neither list.
            let projectURL = directory.appendingPathComponent("project.json")
            guard fileManager.fileExists(atPath: projectURL.path) else { continue }
            if let project = try? loadUnlocked(id: id) {
                if includingSummaries {
                    listing.summaries.append(summary(for: project, directory: directory))
                    let takes = Set((project.mediaSources ?? []).compactMap(\.takeProjectID))
                    if !takes.isEmpty { takeIDs[project.id] = takes }
                }
            } else if includingUnreadable {
                listing.unreadable.append(StudioUnreadableProject(
                    id: id,
                    createdAt: folderDateProvider?(directory) ?? values.creationDate ?? Date(timeIntervalSince1970: 0),
                    sizeOnDisk: sizeOnDisk(at: directory),
                    hasScreenRecording: recoveryRecording(in: directory, project: nil) != nil
                ))
            }
        }
        if !takeIDs.isEmpty { listing.summaries = StudioProjectSummary.linkingTakes(listing.summaries, takeIDs: takeIDs) }
        listing.summaries.sort { $0.createdAt == $1.createdAt ? $0.id < $1.id : $0.createdAt < $1.createdAt }
        listing.unreadable.sort { $0.createdAt == $1.createdAt ? $0.id < $1.id : $0.createdAt < $1.createdAt }
        return listing
    }

    private func deleteUnlocked(id: String) throws {
        try Self.validateProjectID(id)
        guard exportCounts[id] == nil else { throw StudioLibraryActionError.inUse }
        let directory = projectDirectoryUnchecked(for: id)
        if fileManager.fileExists(atPath: directory.path) {
            try fileManager.removeItem(at: directory)
        }
    }

    private func unfinishedRecordingIDsUnlocked(inUseProjectIDs: Set<String>) throws -> [String] {
        guard fileManager.fileExists(atPath: rootURL.path) else { return [] }
        let contents = try fileManager.contentsOfDirectory(
            at: rootURL,
            includingPropertiesForKeys: [.creationDateKey, .contentModificationDateKey, .isDirectoryKey],
            options: [.skipsHiddenFiles]
        )
        let cutoff = now().addingTimeInterval(-24 * 60 * 60)
        var ids: [String] = []
        for directory in contents {
            let id = directory.lastPathComponent
            let values = try directory.resourceValues(forKeys: [.creationDateKey, .contentModificationDateKey, .isDirectoryKey])
            guard values.isDirectory == true,
                  Self.isValidProjectID(id),
                  !inUseProjectIDs.contains(id) else {
                continue
            }
            let projectJSONURL = directory.appendingPathComponent("project.json")
            guard !fileManager.fileExists(atPath: projectJSONURL.path) else { continue }
            let folderDate = folderDateProvider?(directory)
                ?? values.creationDate
                ?? values.contentModificationDate
                ?? Date(timeIntervalSince1970: 0)
            if folderDate < cutoff {
                ids.append(id)
            }
        }
        return ids.sorted()
    }

    private func projectDirectoryUnchecked(for id: String) -> URL {
        rootURL.appendingPathComponent(id, isDirectory: true)
    }

    private func summary(for project: StudioProject, directory: URL) -> StudioProjectSummary {
        let isFlat = project.sources.screen.external
        let sourceExists: Bool
        if project.hasNoRootRecording {
            // A plan with nothing recorded has no recording to be missing.
            sourceExists = true
        } else if isFlat {
            sourceExists = fileManager.fileExists(atPath: URL(fileURLWithPath: project.sources.screen.file).standardizedFileURL.path)
        } else {
            sourceExists = fileManager.fileExists(atPath: directory.appendingPathComponent(project.sources.screen.file).path)
        }
        // Looked at where each video was saved. One on a drive that is not connected, or in a
        // folder the app may no longer read, counts as not there, which keeps the project: the
        // safe side of not knowing.
        let exportMissing = !project.exports.isEmpty && !project.exports.contains { isStillWhereItWasSaved($0) }
        return StudioProjectSummary(
            id: project.id,
            name: project.name,
            createdAt: project.createdAt,
            lastOpenedAt: project.lastOpenedAt,
            isDraft: project.exports.isEmpty,
            isFlat: isFlat,
            keepSources: project.keepSources,
            sizeOnDisk: sizeOnDisk(at: directory),
            sourceExists: sourceExists,
            exportMissing: exportMissing,
            isPlanned: project.schemaVersion >= 2 && project.plan != nil,
            isPlanOnly: project.isPlanOnly,
            openSegmentCount: project.schemaVersion >= 2 ? project.openPlanSegments.count : 0
        )
    }

    /// Whether the video of an export is still where it was saved: a file is at its path and,
    /// where the export says how large the video was, the file is that large. A file of another
    /// size is another video that has taken the name, or the same one changed since. Either way
    /// it is not what the project exported, and counting it would let cleanup remove a project
    /// that holds the only copy of its recording.
    private func isStillWhereItWasSaved(_ export: StudioExport) -> Bool {
        guard !export.path.isEmpty else { return false }
        let url = URL(fileURLWithPath: export.path).standardizedFileURL
        // A folder that has taken the video's name is not the video.
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: url.path, isDirectory: &isDirectory), !isDirectory.boolValue else {
            return false
        }
        guard let bytes = export.bytes, bytes > 0 else { return true }
        return fileSize(of: url) == bytes
    }

    /// The size of a file in bytes, or nil where there is no file or its size cannot be read.
    private func fileSize(of url: URL) -> Int64? {
        guard let size = (try? url.resourceValues(forKeys: [.fileSizeKey]))?.fileSize else { return nil }
        return Int64(size)
    }

    private func sizeOnDisk(at url: URL) -> Int64 {
        guard let enumerator = fileManager.enumerator(
            at: url,
            includingPropertiesForKeys: [.totalFileAllocatedSizeKey, .fileAllocatedSizeKey, .isRegularFileKey],
            options: [.skipsHiddenFiles]
        ) else {
            return 0
        }

        var total: Int64 = 0
        for case let fileURL as URL in enumerator {
            guard let values = try? fileURL.resourceValues(forKeys: [.totalFileAllocatedSizeKey, .fileAllocatedSizeKey, .isRegularFileKey]),
                  values.isRegularFile == true else {
                continue
            }
            total += Int64(values.totalFileAllocatedSize ?? values.fileAllocatedSize ?? 0)
        }
        return total
    }

    private func normalizedPath(_ path: String) -> String {
        Self.exportKey(forPath: path)
    }

    private func validBackgroundImage(_ image: String?) -> String? {
        guard let image else { return nil }
        return StudioJSON.isPlainFileName(image) ? image : nil
    }
}

struct StudioExportDestination: Equatable {
    let url: URL
    let size: UInt64?
    let modified: Date?
    private let version: FileVersion?

    private struct FileVersion: Equatable {
        let device: Int32
        let inode: UInt64
        let changedSeconds: Int64
        let changedNanoseconds: Int64
    }

    init(url: URL) throws {
        self.url = url
        if FileManager.default.fileExists(atPath: url.path) {
            var info = stat()
            try url.withUnsafeFileSystemRepresentation { path in
                guard let path else { throw CocoaError(.fileWriteInvalidFileName) }
                guard Darwin.lstat(path, &info) == 0 else {
                    throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
                }
            }
            guard info.st_mode & mode_t(S_IFMT) == mode_t(S_IFREG) else {
                throw CocoaError(.fileWriteInvalidFileName)
            }
            size = UInt64(info.st_size)
            modified = Date(timeIntervalSince1970: Double(info.st_mtimespec.tv_sec)
                + Double(info.st_mtimespec.tv_nsec) / 1_000_000_000)
            version = FileVersion(device: info.st_dev, inode: info.st_ino,
                changedSeconds: Int64(info.st_ctimespec.tv_sec), changedNanoseconds: Int64(info.st_ctimespec.tv_nsec))
        } else {
            size = nil
            modified = nil
            version = nil
        }
    }

    func commit(staged: URL) throws {
        guard try StudioExportDestination(url: url) == self else {
            throw NSError(domain: "TinyClipsStudioExport", code: 2, userInfo: [
                NSLocalizedDescriptionKey: "The selected output file changed while exporting. Export again to confirm its replacement."
            ])
        }
        if size != nil {
            _ = try FileManager.default.replaceItemAt(url, withItemAt: staged)
        } else {
            try FileManager.default.moveItem(at: staged, to: url)
        }
    }
}

// MARK: - Screen Recording

/// The way out for a recording that Studio cannot show: its screen recording, copied to where
/// saved videos go, as an ordinary video. The project is left as it is.
enum StudioScreenRecording {
    enum SaveError: LocalizedError, Equatable {
        /// The project has no screen recording in its folder.
        case nothingToSave

        /// Every name the copy was tried under had been taken by another file.
        case noFreeName(String)

        var errorDescription: String? {
            switch self {
            case .nothingToSave:
                return "This project has no screen recording to save."
            case .noFreeName(let name):
                return "Another file was saved as \(name) while the recording was being copied, and no free name was found for the video."
            }
        }
    }

    /// How many names a finished copy is tried under before it is given up.
    static let attempts = 5

    /// Copies a project's screen recording to a new video file and returns where it went. The
    /// copy never takes the place of a file that is there. This reads and writes the whole
    /// recording, so it is for a background task.
    ///
    /// - Parameter makeOutputURL: Returns the URL to write, in the folder and with the name the
    ///   app gives a saved video. Asked once before the copy, and again when a file has taken
    ///   that name by the time the copy is finished.
    static func save(
        store: StudioProjectStore,
        id: String,
        fileManager: FileManager = .default,
        makeOutputURL: (_ fileExtension: String) -> URL
    ) throws -> URL {
        guard let sourceURL = store.screenRecordingURL(id: id) else {
            throw SaveError.nothingToSave
        }

        let fileExtension = sourceURL.pathExtension.lowercased()
        var targetURL = makeOutputURL(fileExtension)
        let folderURL = targetURL.deletingLastPathComponent()
        try fileManager.createDirectory(at: folderURL, withIntermediateDirectories: true)

        // Copied under a name of its own first, in the same folder, so that no half-written
        // video is ever to be seen under a video's name.
        let stagedURL = folderURL.appendingPathComponent(".studio-copy.\(UUID().uuidString.lowercased()).tmp")
        do {
            try fileManager.copyItem(at: sourceURL, to: stagedURL)
            let values = try stagedURL.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
            guard values.isRegularFile == true, values.isSymbolicLink != true else { throw SaveError.nothingToSave }
            // A copy keeps the dates of what it was copied from. The Clips Library sorts by
            // the day a file was made and archives the old ones, and this video is made now.
            let savedAt = Date()
            try? fileManager.setAttributes(
                [.creationDate: savedAt, .modificationDate: savedAt],
                ofItemAtPath: stagedURL.path
            )
            for attempt in 1...attempts {
                do {
                    // A move never replaces: it fails where a file already has the name.
                    try fileManager.moveItem(at: stagedURL, to: targetURL)
                    return targetURL
                } catch let error as CocoaError where error.code == .fileWriteFileExists {
                    guard attempt < attempts else {
                        throw SaveError.noFreeName(targetURL.lastPathComponent)
                    }
                    targetURL = makeOutputURL(fileExtension)
                }
            }
            throw SaveError.noFreeName(targetURL.lastPathComponent)
        } catch {
            try? fileManager.removeItem(at: stagedURL)
            throw error
        }
    }
}

// MARK: - Background Images

enum StudioBackgroundImageError: LocalizedError, Equatable {
    case unsupported
    case animated
    case tooLarge
    case damaged
    case missingProjectFolder

    var errorDescription: String? {
        switch self {
        case .unsupported: "Choose a still PNG, JPEG, or WebP image."
        case .animated: "Animated images can't be used as a background. Choose a still image."
        case .tooLarge: "Choose a background image of 32 megapixels or less."
        case .damaged: "The background image is incomplete or damaged."
        case .missingProjectFolder: "The Studio project folder is missing."
        }
    }
}

/// Copies an image the user chose into a Studio project folder for the canvas background.
enum StudioBackgroundImageImporter {
    static let fileNamePrefix = "background-"
    static let maximumPixels = 32_000_000

    /// Whether `name` has the form of an imported background: `background-`, 16 hex digits and an image extension.
    static func isContentFileName(_ name: String) -> Bool {
        guard name.hasPrefix(fileNamePrefix) else { return false }
        let url = URL(fileURLWithPath: name)
        let hash = url.deletingPathExtension().lastPathComponent.dropFirst(fileNamePrefix.count)
        return ["png", "jpg", "webp"].contains(url.pathExtension)
            && hash.count == 16
            && hash.allSatisfy { "0123456789abcdef".contains($0) }
    }

    /// Checks that `source` is a still PNG, JPEG, or WebP image of 32 megapixels or less and
    /// copies it into `projectDirectory`. The copy is named after its content, so choosing the
    /// same image again reuses it, and a copy an undo may still point at is never overwritten.
    /// Returns the plain file name.
    static func importImage(from source: URL, into projectDirectory: URL) throws -> String {
        let fileManager = FileManager.default
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: projectDirectory.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            throw StudioBackgroundImageError.missingProjectFolder
        }

        let data = try Data(contentsOf: source, options: .mappedIfSafe)
        let fileExtension = try validate(data)
        let hash = String(SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined().prefix(16))
        let fileName = fileNamePrefix + hash + "." + fileExtension
        let destination = projectDirectory.appendingPathComponent(fileName)
        if fileManager.fileExists(atPath: destination.path) {
            return fileName
        }

        let staging = projectDirectory.appendingPathComponent(".\(fileName).\(UUID().uuidString).tmp")
        defer { try? fileManager.removeItem(at: staging) }
        try data.write(to: staging)
        do {
            try fileManager.moveItem(at: staging, to: destination)
        } catch where fileManager.fileExists(atPath: destination.path) {
            // Another import of the same image finished first; its copy has the same bytes.
        }
        return fileName
    }

    /// Returns the file extension for a still PNG, JPEG, or WebP image Studio can draw.
    static func validate(_ data: Data) throws -> String {
        guard let source = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              let type = CGImageSourceGetType(source) as String? else {
            throw StudioBackgroundImageError.unsupported
        }
        let fileExtension: String
        switch type {
        case "public.png": fileExtension = "png"
        case "public.jpeg": fileExtension = "jpg"
        case "org.webmproject.webp": fileExtension = "webp"
        default: throw StudioBackgroundImageError.unsupported
        }
        guard CGImageSourceGetCount(source) == 1 else { throw StudioBackgroundImageError.animated }
        let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any]
        guard let width = properties?[kCGImagePropertyPixelWidth] as? Int,
              let height = properties?[kCGImagePropertyPixelHeight] as? Int,
              width > 0, height > 0 else {
            throw StudioBackgroundImageError.unsupported
        }
        guard width * height <= maximumPixels else { throw StudioBackgroundImageError.tooLarge }
        // A readable header does not promise readable pixels: ImageIO fills a cut-short file with gray,
        // so check the file reaches its end before decoding the pixels as the renderer will.
        guard hasCompleteStructure(data, type: type),
              CGImageSourceGetStatus(source) == .statusComplete,
              CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete,
              CGImageSourceCreateImageAtIndex(
                source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary) != nil else {
            throw StudioBackgroundImageError.damaged
        }
        return fileExtension
    }

    static func hasCompleteStructure(_ data: Data, type: String) -> Bool {
        let bytes = [UInt8](data)
        switch type {
        case "public.png": return pngReachesEnd(bytes)
        case "public.jpeg": return jpegReachesEnd(bytes)
        case "org.webmproject.webp": return webpReachesEnd(bytes)
        default: return false
        }
    }

    private static func pngReachesEnd(_ bytes: [UInt8]) -> Bool {
        var offset = 8
        while offset + 12 <= bytes.count {
            let length = bytes[offset..<offset + 4].reduce(0) { $0 << 8 | Int($1) }
            let isEnd = bytes[offset + 4..<offset + 8].elementsEqual(Array("IEND".utf8))
            offset += 12 + length
            if offset > bytes.count { return false }
            if isEnd { return true }
        }
        return false
    }

    /// Walks the header segments to the first scan, then looks for the end-of-image marker.
    /// Scan data stuffs any 0xFF byte, so an 0xFFD9 after it can only be the real end.
    private static func jpegReachesEnd(_ bytes: [UInt8]) -> Bool {
        guard bytes.count >= 4, bytes[0] == 0xFF, bytes[1] == 0xD8 else { return false }
        var offset = 2
        while offset + 4 <= bytes.count {
            guard bytes[offset] == 0xFF else { return false }
            let marker = bytes[offset + 1]
            if marker == 0xFF { offset += 1; continue }
            let length = Int(bytes[offset + 2]) << 8 | Int(bytes[offset + 3])
            offset += 2 + length
            if offset > bytes.count { return false }
            if marker == 0xDA { break }
        }
        guard offset < bytes.count else { return false }
        var index = offset
        while index + 1 < bytes.count {
            if bytes[index] == 0xFF && bytes[index + 1] == 0xD9 { return true }
            index += 1
        }
        return false
    }

    private static func webpReachesEnd(_ bytes: [UInt8]) -> Bool {
        guard bytes.count >= 12 else { return false }
        let size = bytes[4..<8].reversed().reduce(0) { $0 << 8 | Int($1) }
        return size + 8 <= bytes.count
    }
}

enum StudioAnnotationImageImporter {
    static let maximumPixels = 32_000_000
    /// The names a still image the Image tool and agents can add may have.
    static let fileExtensions = ["png", "jpg", "jpeg", "heic", "heif", "webp"]

    static func importImage(from url: URL, into projectDirectory: URL) throws -> StudioOverlaySource {
        try importImageWithReceipt(from: url, into: projectDirectory).source
    }

    static func importImageWithReceipt(from url: URL, into projectDirectory: URL)
        throws -> (source: StudioOverlaySource, copiedNewFile: Bool) {
        let manager = FileManager.default
        let directoryValues = try projectDirectory.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
        guard directoryValues.isDirectory == true, directoryValues.isSymbolicLink != true else {
            throw StudioProjectFolderError.notAProjectFile
        }
        let inputValues = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey])
        guard inputValues.isRegularFile == true, inputValues.isSymbolicLink != true,
              let fileSize = inputValues.fileSize, fileSize > 0 else {
            throw StudioProjectFolderError.missingFile(url.lastPathComponent)
        }
        guard fileSize <= 128 * 1024 * 1024 else {
            throw StudioProjectError.invalidProject("The image must be smaller than 128 MB.")
        }
        let data = try Data(contentsOf: url, options: .mappedIfSafe)
        guard let imageSource = CGImageSourceCreateWithData(data as CFData, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(imageSource) == 1,
              let type = CGImageSourceGetType(imageSource) as String?,
              let properties = CGImageSourceCopyPropertiesAtIndex(imageSource, 0, nil) as? [CFString: Any],
              let pixelWidth = properties[kCGImagePropertyPixelWidth] as? Int,
              let pixelHeight = properties[kCGImagePropertyPixelHeight] as? Int,
              pixelWidth > 0, pixelHeight > 0, pixelWidth <= maximumPixels / pixelHeight,
              CGImageSourceCreateImageAtIndex(imageSource, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary) != nil,
              CGImageSourceGetStatus(imageSource) == .statusComplete,
              CGImageSourceGetStatusAtIndex(imageSource, 0) == .statusComplete else {
            throw StudioProjectError.invalidProject("Choose a supported PNG, JPEG, HEIC, or WebP image smaller than 32 megapixels.")
        }
        let fileExtension: String
        switch type {
        case "public.png": fileExtension = "png"
        case "public.jpeg": fileExtension = "jpg"
        case "public.heic", "public.heif": fileExtension = "heic"
        case "org.webmproject.webp": fileExtension = "webp"
        default: throw StudioProjectError.invalidProject("Choose a supported PNG, JPEG, HEIC, or WebP image.")
        }
        let orientation = properties[kCGImagePropertyOrientation] as? Int ?? 1
        let width = (5...8).contains(orientation) ? pixelHeight : pixelWidth
        let height = (5...8).contains(orientation) ? pixelWidth : pixelHeight
        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        let name = "annotation-\(digest.prefix(16)).\(fileExtension)"
        let destination = projectDirectory.appendingPathComponent(name)
        var copiedNewFile = false
        if !manager.fileExists(atPath: destination.path) {
            let staging = projectDirectory.appendingPathComponent(".\(name).\(UUID().uuidString).tmp")
            defer { try? manager.removeItem(at: staging) }
            try data.write(to: staging, options: .atomic)
            do {
                try manager.moveItem(at: staging, to: destination)
                copiedNewFile = true
            } catch where manager.fileExists(atPath: destination.path) {
                // Another import of the same content completed first.
            }
        }
        do {
            let installedValues = try destination.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
            guard installedValues.isRegularFile == true, installedValues.isSymbolicLink != true,
                  try Data(contentsOf: destination, options: .mappedIfSafe) == data else {
                throw StudioProjectError.invalidProject("The image could not be safely copied into the Studio project.")
            }
        } catch {
            if copiedNewFile { try? manager.removeItem(at: destination) }
            throw error
        }
        return (
            StudioOverlaySource(id: UUID().uuidString.lowercased(), file: name, width: width, height: height),
            copiedNewFile
        )
    }
}

/// Copies a chosen video into a Studio project for a video annotation (section 6.10 of the project format).
enum StudioAnnotationVideoImporter {
    static let maximumBytes = 2 * 1024 * 1024 * 1024
    static let maximumSide = 4096
    static let fileExtensions = ["mp4", "m4v", "mov"]
    static let unsupportedMessage = "Choose an MP4 or QuickTime video that is 4096 pixels or less on its longer side."

    static func importVideo(from url: URL, into projectDirectory: URL) async throws -> StudioOverlaySource {
        let manager = FileManager.default
        let directoryValues = try projectDirectory.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
        guard directoryValues.isDirectory == true, directoryValues.isSymbolicLink != true else {
            throw StudioProjectFolderError.notAProjectFile
        }
        let inputValues = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey])
        guard inputValues.isRegularFile == true, inputValues.isSymbolicLink != true,
              let fileSize = inputValues.fileSize, fileSize > 0 else {
            throw StudioProjectFolderError.missingFile(url.lastPathComponent)
        }
        guard fileSize <= maximumBytes else {
            throw StudioProjectError.invalidProject("The video must be smaller than 2 GB.")
        }
        let fileExtension = url.pathExtension.lowercased()
        guard fileExtensions.contains(fileExtension) else {
            throw StudioProjectError.invalidProject(unsupportedMessage)
        }

        // The copy is what is probed, so the registry describes exactly the file the project keeps.
        // It is staged hidden but keeps its extension, which AVFoundation reads its container from.
        let name = "annotation-video-\(UUID().uuidString.lowercased()).\(fileExtension)"
        let destination = projectDirectory.appendingPathComponent(name)
        let staging = projectDirectory.appendingPathComponent(".\(name)")
        defer { try? manager.removeItem(at: staging) }
        try manager.copyItem(at: url, to: staging)
        try Task.checkCancellation()
        let probe = try await probe(staging)
        try Task.checkCancellation()
        try manager.moveItem(at: staging, to: destination)
        return StudioOverlaySource(id: UUID().uuidString.lowercased(), kind: .video, file: name,
                                   width: probe.width, height: probe.height, duration: probe.duration, hasAudio: probe.hasAudio)
    }

    /// The upright size and playable length of a video's first video track, once one of its frames has decoded.
    static func probe(_ url: URL) async throws -> (width: Int, height: Int, duration: Double, hasAudio: Bool) {
        let asset = AVURLAsset(url: url, options: [
            AVURLAssetReferenceRestrictionsKey: AVAssetReferenceRestrictions.forbidAll.rawValue,
            AVURLAssetPreferPreciseDurationAndTimingKey: true,
        ])
        guard try await asset.load(.isPlayable),
              let track = try await asset.loadTracks(withMediaType: .video).first else {
            throw StudioProjectError.invalidProject(unsupportedMessage)
        }
        let (size, transform, range) = try await track.load(.naturalSize, .preferredTransform, .timeRange)
        let upright = CGRect(origin: .zero, size: size).applying(transform).standardized.size
        let duration = range.duration.seconds
        guard let width = Int(exactly: upright.width.rounded()), width > 0, width <= maximumSide,
              let height = Int(exactly: upright.height.rounded()), height > 0, height <= maximumSide,
              duration.isFinite, duration > 0 else {
            throw StudioProjectError.invalidProject(unsupportedMessage)
        }
        // A plausible header isn't enough: make sure the local decoder can actually read a frame.
        let generator = AVAssetImageGenerator(asset: asset)
        generator.maximumSize = CGSize(width: 32, height: 32)
        do {
            _ = try await generator.image(at: range.start)
        } catch {
            throw StudioProjectError.invalidProject(unsupportedMessage)
        }
        let hasAudio = !(try await asset.loadTracks(withMediaType: .audio)).isEmpty
        return (width, height, duration, hasAudio)
    }
}
