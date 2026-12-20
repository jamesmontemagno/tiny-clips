import Foundation

// MARK: - Enums

enum StudioMouseButton: String, StudioStringEnum {
    case left
    case right
    case middle
    case other

    static let defaultValue: StudioMouseButton = .left
}

enum StudioCaptureKind: String, StudioStringEnum {
    case display
    case region
    case window

    static let defaultValue: StudioCaptureKind = .display
}

// MARK: - Events

struct StudioEvents: Codable, Equatable, Sendable {
    var schemaVersion: Int
    var capture: StudioCaptureInfo {
        didSet { preparePointerTrack() }
    }
    var clicks: [StudioClickEvent] {
        didSet { preparePointerTrack() }
    }
    /// Set the samples as a whole. Each assignment prepares all of them again (see
    /// `preparedCursorSamples`), so appending one at a time to a long list is slow.
    var cursor: [StudioCursorSample] {
        didSet {
            preparedCursorSamples = StudioPreparedCursorSamples(cursor)
            preparePointerTrack()
        }
    }
    /// The pointer images of a recording Studio draws the pointer for (section 4). Written only
    /// when there are any.
    var cursorShapes: [StudioCursorShape] {
        didSet { preparePointerTrack() }
    }
    var cameraCorners: [StudioCameraCornerEvent]
    var markers: [StudioJSONValue]
    var extra: [String: StudioJSONValue]

    /// `cursor` in time order with its points clamped to the frame. Derived from `cursor`, kept in
    /// step with it, and not written to the file. A zoom that follows the pointer reads it for
    /// every frame, and a long recording has a hundred thousand samples, so it is made once here.
    private(set) var preparedCursorSamples: StudioPreparedCursorSamples

    /// What Studio needs to draw the pointer at any time (section 6.11), or nil when the pointer
    /// is in the video. Derived from the events like `preparedCursorSamples`, and not written.
    private(set) var pointerTrack: StudioPointerTrack?

    init(
        schemaVersion: Int = 1,
        capture: StudioCaptureInfo = StudioCaptureInfo(),
        clicks: [StudioClickEvent] = [],
        cursor: [StudioCursorSample] = [],
        cursorShapes: [StudioCursorShape] = [],
        cameraCorners: [StudioCameraCornerEvent] = [],
        markers: [StudioJSONValue] = [],
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.schemaVersion = schemaVersion
        self.capture = capture
        self.clicks = clicks
        self.cursor = cursor
        self.cursorShapes = cursorShapes
        self.cameraCorners = cameraCorners
        self.markers = markers
        self.extra = extra
        self.preparedCursorSamples = StudioPreparedCursorSamples(cursor)
        self.pointerTrack = StudioPointerTrack.make(capture: capture, cursor: cursor, clicks: clicks, shapes: cursorShapes)
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        schemaVersion = try container.decodeInt("schemaVersion", default: 1)
        guard schemaVersion <= StudioJSON.supportedEventsSchemaVersion else {
            throw StudioProjectError.unsupportedVersion(schemaVersion)
        }
        capture = try container.decodeIfPresent(StudioCaptureInfo.self, forKey: StudioJSONKey("capture")) ?? StudioCaptureInfo()
        clicks = try container.decodeCompactArray("clicks", default: [])
        cursor = try container.decodeCompactArray("cursor", default: [])
        cursorShapes = try container.decodeCompactArray("cursorShapes", default: [])
        cameraCorners = try container.decodeCompactArray("cameraCorners", default: [])
        markers = try container.decodeCompactArray("markers", default: [])
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["schemaVersion", "capture", "clicks", "cursor", "cursorShapes", "cameraCorners", "markers"])
        preparedCursorSamples = StudioPreparedCursorSamples(cursor)
        pointerTrack = StudioPointerTrack.make(capture: capture, cursor: cursor, clicks: clicks, shapes: cursorShapes)
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(schemaVersion, forKey: StudioJSONKey("schemaVersion"))
        try container.encode(capture, forKey: StudioJSONKey("capture"))
        try container.encode(clicks, forKey: StudioJSONKey("clicks"))
        try container.encode(cursor, forKey: StudioJSONKey("cursor"))
        if !cursorShapes.isEmpty {
            try container.encode(cursorShapes, forKey: StudioJSONKey("cursorShapes"))
        }
        try container.encode(cameraCorners, forKey: StudioJSONKey("cameraCorners"))
        try container.encode(markers, forKey: StudioJSONKey("markers"))
    }

    private mutating func preparePointerTrack() {
        pointerTrack = StudioPointerTrack.make(capture: capture, cursor: cursor, clicks: clicks, shapes: cursorShapes)
    }
}

// MARK: - Prepared Cursor Samples

/// Cursor samples ready for `focus(at:)`: in time order, samples with the same time in the order
/// they were stored, and every point clamped to the frame (section 6.8 of the project format).
struct StudioPreparedCursorSamples: Equatable, Sendable {
    struct Sample: Equatable, Sendable {
        var t: Double
        var x: Double
        var y: Double
    }

    private(set) var samples: [Sample]

    init(_ cursor: [StudioCursorSample] = []) {
        samples = cursor
            .enumerated()
            .map { (index: $0.offset, sample: Sample(t: $0.element.t, x: StudioCanvasMath.clamped($0.element.x, 0, 1), y: StudioCanvasMath.clamped($0.element.y, 0, 1))) }
            .sorted {
                if $0.sample.t == $1.sample.t { return $0.index < $1.index }
                return $0.sample.t < $1.sample.t
            }
            .map(\.sample)
    }

    var isEmpty: Bool { samples.isEmpty }

    /// The pointer's mean position over the second centered on `time`, or nil without samples. A
    /// sample lasts until the next one. Before the first sample the pointer counts as being at
    /// the first, and after the last at the last.
    func focus(at time: Double) -> (x: Double, y: Double)? {
        guard !samples.isEmpty else { return nil }
        let start = time - 0.5
        let end = time + 0.5

        // The sample the pointer is at when the second begins. Every one before it has ended by then.
        var index = sampleIndex(atOrBefore: start)
        var x = 0.0
        var y = 0.0

        while index < samples.count {
            let intervalStart = index == 0 ? -Double.infinity : samples[index].t
            if intervalStart >= end { break }
            let intervalEnd = index + 1 == samples.count ? Double.infinity : samples[index + 1].t
            let length = max(0, min(end, intervalEnd) - max(start, intervalStart))
            x += samples[index].x * length
            y += samples[index].y * length
            if intervalEnd >= end { break }
            index += 1
        }

        return (x, y)
    }

    /// The last sample at or before `time`, or the first sample when there is none.
    private func sampleIndex(atOrBefore time: Double) -> Int {
        var low = 0
        var high = samples.count
        while low < high {
            let mid = low + (high - low) / 2
            if samples[mid].t <= time {
                low = mid + 1
            } else {
                high = mid
            }
        }
        return max(0, low - 1)
    }
}

struct StudioCaptureInfo: Codable, Equatable, Sendable {
    var width: Int
    var height: Int
    var scale: Double
    var kind: StudioCaptureKind
    /// False when the screen video was recorded without the pointer, so Studio draws it
    /// (section 4). Nil when the file does not say, which means the pointer is in the video. Only
    /// a boolean is read here; any other value stays in `extra`.
    var cursorInVideo: Bool?
    var extra: [String: StudioJSONValue]

    init(width: Int = 0, height: Int = 0, scale: Double = 1, kind: StudioCaptureKind = .display, cursorInVideo: Bool? = nil, extra: [String: StudioJSONValue] = [:]) {
        self.width = width
        self.height = height
        self.scale = scale
        self.kind = kind
        self.cursorInVideo = cursorInVideo
        self.extra = extra
    }

    /// Whether Studio draws the pointer of this recording (section 6.11).
    var drawsPointer: Bool { cursorInVideo == false }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        width = try container.decodeInt("width", default: 0)
        height = try container.decodeInt("height", default: 0)
        scale = try container.decodeDouble("scale", default: 1)
        kind = try container.decodeEnum("kind", default: .display)
        cursorInVideo = try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("cursorInVideo"))
        var known: Set<String> = ["width", "height", "scale", "kind"]
        if cursorInVideo != nil { known.insert("cursorInVideo") }
        extra = try StudioJSON.decodeExtra(from: container, excluding: known)
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encode(scale, forKey: StudioJSONKey("scale"))
        try container.encode(kind, forKey: StudioJSONKey("kind"))
        if let cursorInVideo {
            try container.encode(cursorInVideo, forKey: StudioJSONKey("cursorInVideo"))
        }
    }
}

struct StudioClickEvent: Codable, Equatable, Sendable {
    var t: Double
    var x: Double
    var y: Double
    var button: StudioMouseButton
    var extra: [String: StudioJSONValue]

    init(t: Double = 0, x: Double = 0, y: Double = 0, button: StudioMouseButton = .left, extra: [String: StudioJSONValue] = [:]) {
        self.t = t
        self.x = x
        self.y = y
        self.button = button
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        t = try container.decodeDouble("t", default: 0)
        x = try container.decodeDouble("x", default: 0)
        y = try container.decodeDouble("y", default: 0)
        button = try container.decodeEnum("button", default: .left)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["t", "x", "y", "button"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(t, forKey: StudioJSONKey("t"))
        try container.encode(x, forKey: StudioJSONKey("x"))
        try container.encode(y, forKey: StudioJSONKey("y"))
        try container.encode(button, forKey: StudioJSONKey("button"))
    }
}

struct StudioCursorSample: Codable, Equatable, Sendable {
    var t: Double
    var x: Double
    var y: Double
    /// The `id` of the pointer image in `cursorShapes` from this sample on (section 4).
    var shape: String?
    /// True while the system hid the pointer. Written only when true.
    var hidden: Bool?
    var extra: [String: StudioJSONValue]

    init(t: Double = 0, x: Double = 0, y: Double = 0, shape: String? = nil, hidden: Bool? = nil, extra: [String: StudioJSONValue] = [:]) {
        self.t = t
        self.x = x
        self.y = y
        self.shape = shape
        self.hidden = hidden
        self.extra = extra
    }

    var isHidden: Bool { hidden == true }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        t = try container.decodeDouble("t", default: 0)
        x = try container.decodeDouble("x", default: 0)
        y = try container.decodeDouble("y", default: 0)
        // A value of another type is not a shape or a flag, and is kept as it was written.
        shape = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("shape"))
        hidden = try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("hidden"))
        var known: Set<String> = ["t", "x", "y"]
        if shape != nil { known.insert("shape") }
        if hidden != nil { known.insert("hidden") }
        extra = try StudioJSON.decodeExtra(from: container, excluding: known)
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(t, forKey: StudioJSONKey("t"))
        try container.encode(x, forKey: StudioJSONKey("x"))
        try container.encode(y, forKey: StudioJSONKey("y"))
        if let shape {
            try container.encode(shape, forKey: StudioJSONKey("shape"))
        }
        if hidden == true {
            try container.encode(true, forKey: StudioJSONKey("hidden"))
        }
    }
}

/// A pointer image a recording saw (section 4). `image` is a base64 PNG with straight alpha.
/// The sizes are in points of the captured screen, the hotspot from the image's top left.
struct StudioCursorShape: Codable, Equatable, Sendable {
    var id: String
    var image: String
    var width: Double
    var height: Double
    var hotX: Double
    var hotY: Double
    var extra: [String: StudioJSONValue]

    init(id: String = "", image: String = "", width: Double = 0, height: Double = 0, hotX: Double = 0, hotY: Double = 0, extra: [String: StudioJSONValue] = [:]) {
        self.id = id
        self.image = image
        self.width = width
        self.height = height
        self.hotX = hotX
        self.hotY = hotY
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeString("id", default: "")
        image = try container.decodeString("image", default: "")
        width = try container.decodeDouble("width", default: 0)
        height = try container.decodeDouble("height", default: 0)
        hotX = try container.decodeDouble("hotX", default: 0)
        hotY = try container.decodeDouble("hotY", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "image", "width", "height", "hotX", "hotY"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(image, forKey: StudioJSONKey("image"))
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encode(hotX, forKey: StudioJSONKey("hotX"))
        try container.encode(hotY, forKey: StudioJSONKey("hotY"))
    }
}

struct StudioCameraCornerEvent: Codable, Equatable, Sendable {
    var t: Double
    var corner: StudioAnchor
    var extra: [String: StudioJSONValue]

    init(t: Double = 0, corner: StudioAnchor = .bottomRight, extra: [String: StudioJSONValue] = [:]) {
        self.t = t
        self.corner = corner
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        t = try container.decodeDouble("t", default: 0)
        corner = try container.decodeEnum("corner", default: .bottomRight)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["t", "corner"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(t, forKey: StudioJSONKey("t"))
        try container.encode(corner, forKey: StudioJSONKey("corner"))
    }
}

/// A layout chosen while recording, at a time on the recording timeline. In events.json these
/// are the entries of `markers`.
struct StudioLayoutMarker: Codable, Equatable, Sendable {
    var t: Double
    var layout: StudioLayout
}
