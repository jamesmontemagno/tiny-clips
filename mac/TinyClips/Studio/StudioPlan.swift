import Foundation

// MARK: - Plan

/// The segments written before a Studio video is recorded (studio-project-format.md section 17).
struct StudioPlan: Codable, Equatable, Sendable {
    var segments: [StudioPlanSegment]
    var extra: [String: StudioJSONValue]

    init(segments: [StudioPlanSegment] = [], extra: [String: StudioJSONValue] = [:]) {
        self.segments = segments
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        try container.requireArrayOfObjects("segments", path: "plan.segments")
        segments = try container.decodeCompactArray("segments", default: [])
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["segments"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(segments, forKey: StudioJSONKey("segments"))
    }
}

enum StudioSegmentStatus: String, StudioStringEnum, CaseIterable {
    case notRecorded
    case recorded
    case skipped
    case excluded

    static let defaultValue: StudioSegmentStatus = .notRecorded
}

enum StudioCaptureMode: String, StudioStringEnum, CaseIterable {
    case ask
    case screen
    case window
    case region
    /// The camera and microphone only: no display, window or region.
    case camera

    static let defaultValue: StudioCaptureMode = .ask
}

enum StudioTakeOrigin: String, StudioStringEnum {
    case imported
    case recorded

    static let defaultValue: StudioTakeOrigin = .imported
}

struct StudioPlanSegment: Codable, Equatable, Sendable, Identifiable {
    var id: String
    var title: String
    var notes: String?
    var script: String?
    var status: StudioSegmentStatus
    var capture: StudioPlanCapture?
    var recording: StudioPlanRecording?
    var layout: StudioLayout?
    var takes: [StudioPlanTake]
    var activeTakeId: String?
    var extra: [String: StudioJSONValue]

    init(
        id: String,
        title: String = "",
        notes: String? = nil,
        script: String? = nil,
        status: StudioSegmentStatus = .notRecorded,
        capture: StudioPlanCapture? = nil,
        recording: StudioPlanRecording? = nil,
        layout: StudioLayout? = nil,
        takes: [StudioPlanTake] = [],
        activeTakeId: String? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.id = id
        self.title = title
        self.notes = notes
        self.script = script
        self.status = status
        self.capture = capture
        self.recording = recording
        self.layout = layout
        self.takes = takes
        self.activeTakeId = activeTakeId
        self.extra = extra
    }

    var activeTake: StudioPlanTake? {
        guard let activeTakeId else { return nil }
        return takes.first { $0.id == activeTakeId }
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeRequiredID("id", path: "plan.segments[].id")
        title = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("title")) ?? ""
        notes = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("notes"))
        script = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("script"))
        status = try container.decodeEnum("status", default: .notRecorded)
        capture = try container.decodeIfPresent(StudioPlanCapture.self, forKey: StudioJSONKey("capture"))
        if capture?.region?.isValid == false { capture?.region = nil }
        recording = try container.decodeIfPresent(StudioPlanRecording.self, forKey: StudioJSONKey("recording"))
        layout = container.decodeOptionalLayout("layout")
        try container.requireArrayOfObjects("takes", path: "plan.segments[].takes")
        takes = try container.decodeCompactArray("takes", default: [])
        let active = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("activeTakeId"))
        activeTakeId = active?.isEmpty == false ? active : nil
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "id", "title", "notes", "script", "status", "capture", "recording", "layout", "takes", "activeTakeId"
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(title, forKey: StudioJSONKey("title"))
        try container.encodeIfPresent(notes, forKey: StudioJSONKey("notes"))
        try container.encodeIfPresent(script, forKey: StudioJSONKey("script"))
        try container.encode(status, forKey: StudioJSONKey("status"))
        try container.encodeIfPresent(capture, forKey: StudioJSONKey("capture"))
        try container.encodeIfPresent(recording, forKey: StudioJSONKey("recording"))
        try container.encodeIfPresent(layout, forKey: StudioJSONKey("layout"))
        try container.encode(takes, forKey: StudioJSONKey("takes"))
        try container.encodeIfPresent(activeTakeId, forKey: StudioJSONKey("activeTakeId"))
    }
}

/// What a segment records. Only intent: never a handle or ID that lives for one app session.
struct StudioPlanCapture: Codable, Equatable, Sendable {
    var mode: StudioCaptureMode
    var display: StudioPlanDisplay?
    var window: StudioPlanWindow?
    var region: StudioPlanRegion?
    var extra: [String: StudioJSONValue]

    init(
        mode: StudioCaptureMode = .ask,
        display: StudioPlanDisplay? = nil,
        window: StudioPlanWindow? = nil,
        region: StudioPlanRegion? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.mode = mode
        self.display = display
        self.window = window
        self.region = region
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        mode = try container.decodeEnum("mode", default: .ask)
        display = try container.decodeIfPresent(StudioPlanDisplay.self, forKey: StudioJSONKey("display"))
        window = try container.decodeIfPresent(StudioPlanWindow.self, forKey: StudioJSONKey("window"))
        region = try container.decodeIfPresent(StudioPlanRegion.self, forKey: StudioJSONKey("region"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["mode", "display", "window", "region"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(mode, forKey: StudioJSONKey("mode"))
        try container.encodeIfPresent(display, forKey: StudioJSONKey("display"))
        try container.encodeIfPresent(window, forKey: StudioJSONKey("window"))
        try container.encodeIfPresent(region, forKey: StudioJSONKey("region"))
    }
}

struct StudioPlanDisplay: Codable, Equatable, Sendable {
    var name: String?
    var index: Int?
    var extra: [String: StudioJSONValue]

    init(name: String? = nil, index: Int? = nil, extra: [String: StudioJSONValue] = [:]) {
        self.name = name
        self.index = index
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        name = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("name"))
        index = try container.decodeIfPresent(Int.self, forKey: StudioJSONKey("index"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["name", "index"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encodeIfPresent(name, forKey: StudioJSONKey("name"))
        try container.encodeIfPresent(index, forKey: StudioJSONKey("index"))
    }
}

struct StudioPlanWindow: Codable, Equatable, Sendable {
    var appName: String?
    var titleContains: String?
    var extra: [String: StudioJSONValue]

    init(appName: String? = nil, titleContains: String? = nil, extra: [String: StudioJSONValue] = [:]) {
        self.appName = appName
        self.titleContains = titleContains
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        appName = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("appName"))
        titleContains = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("titleContains"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["appName", "titleContains"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encodeIfPresent(appName, forKey: StudioJSONKey("appName"))
        try container.encodeIfPresent(titleContains, forKey: StudioJSONKey("titleContains"))
    }
}

/// A region normalized to its display: 0…1, with a width and height above 0.
struct StudioPlanRegion: Codable, Equatable, Sendable {
    var x: Double
    var y: Double
    var width: Double
    var height: Double
    var extra: [String: StudioJSONValue]

    init(x: Double, y: Double, width: Double, height: Double, extra: [String: StudioJSONValue] = [:]) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
        self.extra = extra
    }

    var isValid: Bool {
        x.isFinite && y.isFinite && width.isFinite && height.isFinite
            && x >= 0 && y >= 0 && width > 0 && height > 0
            && x + width <= 1 + 1e-9 && y + height <= 1 + 1e-9
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        x = try container.decodeDouble("x", default: 0)
        y = try container.decodeDouble("y", default: 0)
        width = try container.decodeDouble("width", default: 0)
        height = try container.decodeDouble("height", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["x", "y", "width", "height"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(x, forKey: StudioJSONKey("x"))
        try container.encode(y, forKey: StudioJSONKey("y"))
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
    }
}

/// Session-only device overrides. Nil keeps the current setting; nothing here is written to settings.
struct StudioPlanRecording: Codable, Equatable, Sendable {
    var microphone: Bool?
    var microphoneDevice: String?
    var systemAudio: Bool?
    var camera: Bool?
    var cameraDevice: String?
    var extra: [String: StudioJSONValue]

    init(
        microphone: Bool? = nil,
        microphoneDevice: String? = nil,
        systemAudio: Bool? = nil,
        camera: Bool? = nil,
        cameraDevice: String? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.microphone = microphone
        self.microphoneDevice = microphoneDevice
        self.systemAudio = systemAudio
        self.camera = camera
        self.cameraDevice = cameraDevice
        self.extra = extra
    }

    var isEmpty: Bool {
        microphone == nil && microphoneDevice == nil && systemAudio == nil && camera == nil && cameraDevice == nil
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        microphone = try container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("microphone"))
        microphoneDevice = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("microphoneDevice"))
        systemAudio = try container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("systemAudio"))
        camera = try container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("camera"))
        cameraDevice = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("cameraDevice"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "microphone", "microphoneDevice", "systemAudio", "camera", "cameraDevice"
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encodeIfPresent(microphone, forKey: StudioJSONKey("microphone"))
        try container.encodeIfPresent(microphoneDevice, forKey: StudioJSONKey("microphoneDevice"))
        try container.encodeIfPresent(systemAudio, forKey: StudioJSONKey("systemAudio"))
        try container.encodeIfPresent(camera, forKey: StudioJSONKey("camera"))
        try container.encodeIfPresent(cameraDevice, forKey: StudioJSONKey("cameraDevice"))
    }
}

struct StudioPlanTake: Codable, Equatable, Sendable, Identifiable {
    var id: String
    var name: String
    var createdAt: Date
    var origin: StudioTakeOrigin
    var sourceIds: [String]
    /// The take's own clips while it is not on the timeline. Nil while it is, or when it has none.
    var clips: [StudioTimelineClip]?
    var extra: [String: StudioJSONValue]

    init(
        id: String,
        name: String = "",
        createdAt: Date = Date(timeIntervalSince1970: 0),
        origin: StudioTakeOrigin = .imported,
        sourceIds: [String] = [],
        clips: [StudioTimelineClip]? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.id = id
        self.name = name
        self.createdAt = Date(timeIntervalSince1970: createdAt.timeIntervalSince1970.rounded(.down))
        self.origin = origin
        self.sourceIds = sourceIds
        self.clips = clips
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeRequiredID("id", path: "plan.segments[].takes[].id")
        name = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("name")) ?? ""
        createdAt = try container.decodeDate("createdAt")
        origin = try container.decodeEnum("origin", default: .imported)
        sourceIds = try container.decodeCompactArray("sourceIds", default: [String]()).filter { !$0.isEmpty }
        try container.requireArrayOfObjects("clips", path: "plan.segments[].takes[].clips")
        let clipsKey = StudioJSONKey("clips")
        if container.contains(clipsKey), try !container.decodeNil(forKey: clipsKey) {
            clips = try container.decode([StudioStashedClip?].self, forKey: clipsKey).compactMap { $0?.clip }
        } else {
            clips = nil
        }
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "id", "name", "createdAt", "origin", "sourceIds", "clips"
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(name, forKey: StudioJSONKey("name"))
        try container.encodeDate(createdAt, forKey: "createdAt")
        try container.encode(origin, forKey: StudioJSONKey("origin"))
        try container.encode(sourceIds, forKey: StudioJSONKey("sourceIds"))
        try container.encodeIfPresent(clips, forKey: StudioJSONKey("clips"))
    }
}

/// A stashed clip whose media source is missing still reads: reconciling drops it (section 17.4).
private struct StudioStashedClip: Decodable {
    let clip: StudioTimelineClip

    init(from decoder: Decoder) throws {
        clip = try StudioTimelineClip(decoder: decoder, stashed: true)
    }
}

extension KeyedDecodingContainer where Key == StudioJSONKey {
    /// A required, non-blank ID.
    func decodeRequiredID(_ key: String, path: String) throws -> String {
        guard let value = try? decodeIfPresent(String.self, forKey: StudioJSONKey(key)),
              !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw StudioProjectError.invalidProject("Required property \(path) is missing.")
        }
        return value
    }

    /// A layout that may be absent: missing, null, non-text and unknown values all read as nil.
    func decodeOptionalLayout(_ key: String) -> StudioLayout? {
        guard let value = try? decodeIfPresent(String.self, forKey: StudioJSONKey(key)) else { return nil }
        return StudioLayout(rawValue: value)
    }

    /// An optional array whose items must be objects. Missing or null reads as empty.
    func requireArrayOfObjects(_ key: String, path: String) throws {
        let codingKey = StudioJSONKey(key)
        guard contains(codingKey), try !decodeNil(forKey: codingKey) else { return }
        guard case .array(let items) = try decode(StudioJSONValue.self, forKey: codingKey) else {
            throw StudioProjectError.invalidProject("Property \(path) must be an array.")
        }
        for item in items {
            switch item {
            case .null, .object: continue
            default: throw StudioProjectError.invalidProject("Each \(path)[] item must be an object.")
            }
        }
    }
}

// MARK: - Plan Queries

extension StudioProject {
    var isPlanned: Bool { plan != nil }

    /// A planned project with nothing on its timeline yet: no preview, no export, no poster.
    var isPlanOnly: Bool {
        schemaVersion >= 2 && plan != nil && (timeline?.clips.isEmpty ?? true)
    }

    /// The segments that still need a take, in plan order.
    var openPlanSegments: [StudioPlanSegment] {
        plan?.segments.filter { $0.status == .notRecorded } ?? []
    }

    /// A planned project with nothing recorded to anchor its root sources yet (section 17.3). Its
    /// root sources are a placeholder that names no file of the project.
    var hasNoRootRecording: Bool {
        schemaVersion >= 2 && plan != nil && (sources.screen.width <= 0 || sources.screen.height <= 0)
    }

    /// The first segment still to record after `segmentID` in plan order, wrapping around, or from
    /// the top when `segmentID` is nil. Nil when every segment has a take or is left out.
    func nextOpenSegmentID(after segmentID: String?) -> String? {
        guard let segments = plan?.segments, !segments.isEmpty else { return nil }
        let start = segmentID.flatMap { id in segments.firstIndex { $0.id == id } }.map { $0 + 1 } ?? 0
        for offset in 0..<segments.count {
            let segment = segments[(start + offset) % segments.count]
            if segment.status == .notRecorded { return segment.id }
        }
        return nil
    }
}

extension StudioPlanSegment {
    /// The title shown for a segment, or "Untitled segment" when it has none.
    var displayTitle: String {
        title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? StudioPlanTemplate.untitledSegment : title
    }
}
