import Foundation

// MARK: - Enums

enum StudioCanvasAspect: String, StudioStringEnum {
    case auto
    case square
    case landscape4x3
    case landscape16x9
    case portrait3x4
    case portrait9x16

    static let defaultValue: StudioCanvasAspect = .auto
}

enum StudioBackgroundStyle: String, StudioStringEnum {
    case none
    case solid
    case gradient
    case image

    static let defaultValue: StudioBackgroundStyle = .gradient
}

enum StudioCameraShape: String, StudioStringEnum {
    case circle
    case roundedRectangle
    case squircle
    case rectangle

    static let defaultValue: StudioCameraShape = .circle
}

enum StudioCameraCutout: String, StudioStringEnum {
    case none
    case blur
    case remove

    static let defaultValue: StudioCameraCutout = .none
}

enum StudioCaptionSize: String, StudioStringEnum {
    case small
    case medium
    case large

    static let defaultValue: StudioCaptionSize = .medium
}

enum StudioCaptionPosition: String, StudioStringEnum {
    case bottom
    case top

    static let defaultValue: StudioCaptionPosition = .bottom
}

enum StudioCaptionAppearance: String, StudioStringEnum {
    case classicOutline
    case contrastPanel
    case boldImpact
    case cleanShadow

    static let defaultValue: StudioCaptionAppearance = .classicOutline
}

enum StudioLayout: String, StudioStringEnum {
    case screen
    case bubble
    case sideBySide
    case camera

    static let defaultValue: StudioLayout = .bubble
}

enum StudioAnchor: String, StudioStringEnum {
    case topLeft
    case topRight
    case bottomLeft
    case bottomRight

    static let defaultValue: StudioAnchor = .bottomRight
}

enum StudioCameraSide: String, StudioStringEnum {
    case leading
    case trailing

    static let defaultValue: StudioCameraSide = .trailing
}

enum StudioTransitionKind: String, StudioStringEnum {
    case cut
    case morph

    static let defaultValue: StudioTransitionKind = .cut
}

enum StudioZoomFocusMode: String, StudioStringEnum {
    case point
    case cursor

    static let defaultValue: StudioZoomFocusMode = .point
}

enum StudioZoomOrigin: String, StudioStringEnum {
    case manual
    case auto

    static let defaultValue: StudioZoomOrigin = .manual
}

/// How a click is drawn (section 6.7 of the project format).
enum StudioClickStyle: String, StudioStringEnum, CaseIterable {
    case ring
    case ripple
    case pulse
    case target
    case burst
    case confetti

    static let defaultValue: StudioClickStyle = .ring

    /// Whether the stroke width changes how the highlight looks: pulse is a filled disc and
    /// confetti is filled chips.
    var usesStrokeWidth: Bool {
        self != .pulse && self != .confetti
    }
}

/// How the pointer reacts to a click (section 6.8 of the project format).
enum StudioClickBounceStyle: String, StudioStringEnum, CaseIterable {
    case pop
    case press
    case spring

    static let defaultValue: StudioClickBounceStyle = .pop
}

// MARK: - Root

struct StudioProject: Codable, Equatable, Sendable {
    var schemaVersion: Int
    var id: String
    var name: String
    var createdAt: Date
    var modifiedAt: Date
    var lastOpenedAt: Date
    var app: StudioAppInfo
    var keepSources: Bool
    var sources: StudioSources
    var mediaSources: [StudioMediaSource]?
    var overlaySources: [StudioOverlaySource]?
    var timeline: StudioTimeline?
    /// The segments of a planned project (section 17). Nil for an unplanned one.
    var plan: StudioPlan?
    var canvas: StudioCanvas
    var screen: StudioScreenStyle
    var camera: StudioCameraStyle
    var scenes: [StudioScene]
    var zooms: [StudioZoom]
    var edits: StudioEdits
    var audio: StudioAudio
    var overlays: StudioOverlays
    var captions: StudioCaptions
    var exports: [StudioExport]
    /// Named ranges of the finished video (section 20). Version 4 only; never written when empty.
    var highlights: [StudioProjectHighlight]
    var extra: [String: StudioJSONValue]

    init(
        schemaVersion: Int = 1,
        id: String,
        name: String = "",
        createdAt: Date = Date(timeIntervalSince1970: 0),
        modifiedAt: Date = Date(timeIntervalSince1970: 0),
        lastOpenedAt: Date = Date(timeIntervalSince1970: 0),
        app: StudioAppInfo = StudioAppInfo(),
        keepSources: Bool = false,
        sources: StudioSources,
        overlaySources: [StudioOverlaySource]? = nil,
        canvas: StudioCanvas = StudioCanvas(),
        screen: StudioScreenStyle = StudioScreenStyle(),
        camera: StudioCameraStyle = StudioCameraStyle(),
        scenes: [StudioScene] = [StudioScene()],
        zooms: [StudioZoom] = [],
        edits: StudioEdits = StudioEdits(),
        audio: StudioAudio = StudioAudio(),
        overlays: StudioOverlays = StudioOverlays(),
        captions: StudioCaptions = StudioCaptions(),
        exports: [StudioExport] = [],
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.schemaVersion = schemaVersion
        self.id = id
        self.name = name
        self.createdAt = createdAt
        self.modifiedAt = modifiedAt
        self.lastOpenedAt = lastOpenedAt
        self.app = app
        self.keepSources = keepSources
        self.sources = sources
        self.mediaSources = nil
        self.overlaySources = overlaySources
        self.timeline = nil
        self.plan = nil
        self.canvas = canvas
        self.screen = screen
        self.camera = camera
        self.scenes = scenes
        self.zooms = zooms
        self.edits = edits
        self.audio = audio
        self.overlays = overlays
        self.captions = captions
        self.exports = exports
        self.highlights = []
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        schemaVersion = try container.decodeInt("schemaVersion", default: 1)
        guard schemaVersion <= StudioJSON.supportedSchemaVersion else {
            throw StudioProjectError.unsupportedVersion(schemaVersion)
        }
        guard let decodedID = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("id")) else {
            throw StudioProjectError.invalidProject("Missing required property id")
        }
        id = decodedID
        name = try container.decodeString("name", default: "")
        createdAt = try container.decodeDate("createdAt")
        modifiedAt = try container.decodeDate("modifiedAt")
        lastOpenedAt = try container.decodeDate("lastOpenedAt")
        app = try container.decodeIfPresent(StudioAppInfo.self, forKey: StudioJSONKey("app")) ?? StudioAppInfo()
        keepSources = try container.decodeBool("keepSources", default: false)
        let planKey = StudioJSONKey("plan")
        if container.contains(planKey), try !container.decodeNil(forKey: planKey) {
            guard case .object = try container.decode(StudioJSONValue.self, forKey: planKey) else {
                throw StudioProjectError.invalidProject("Property plan must be an object.")
            }
            guard schemaVersion >= 2 else {
                throw StudioProjectError.invalidProject("A plan requires schema version 2.")
            }
            plan = try container.decode(StudioPlan.self, forKey: planKey)
        } else {
            plan = nil
        }
        timeline = try container.decodeIfPresent(StudioTimeline.self, forKey: StudioJSONKey("timeline"))
        if schemaVersion == 4, timeline == nil {
            throw StudioProjectError.invalidProject("Studio project version 4 requires a timeline.")
        }
        if plan != nil, timeline?.clips.isEmpty ?? true {
            // An empty plan need not have root source metadata yet (section 17.3).
            sources = (try? container.decodeIfPresent(StudioSources.self, forKey: StudioJSONKey("sources"))) ?? StudioSources()
        } else {
            guard let decodedSources = try container.decodeIfPresent(StudioSources.self, forKey: StudioJSONKey("sources")) else {
                throw StudioProjectError.invalidProject("Missing required property sources.screen")
            }
            sources = decodedSources
        }
        if container.contains(StudioJSONKey("mediaSources")) {
            mediaSources = try container.decodeCompactArray("mediaSources", default: [])
        } else {
            mediaSources = plan == nil ? nil : []
        }
        if container.contains(StudioJSONKey("overlaySources")) {
            overlaySources = try container.decodeCompactArray("overlaySources", default: [])
        } else {
            overlaySources = nil
        }
        if plan != nil, timeline == nil {
            timeline = StudioTimeline()
        }
        canvas = try container.decodeIfPresent(StudioCanvas.self, forKey: StudioJSONKey("canvas")) ?? StudioCanvas()
        screen = try container.decodeIfPresent(StudioScreenStyle.self, forKey: StudioJSONKey("screen")) ?? StudioScreenStyle()
        camera = try container.decodeIfPresent(StudioCameraStyle.self, forKey: StudioJSONKey("camera")) ?? StudioCameraStyle()
        scenes = try container.decodeCompactArray("scenes", default: [StudioScene()])
        if scenes.isEmpty { scenes = [StudioScene()] }
        zooms = try container.decodeCompactArray("zooms", default: [])
        edits = try container.decodeIfPresent(StudioEdits.self, forKey: StudioJSONKey("edits")) ?? StudioEdits()
        audio = try container.decodeIfPresent(StudioAudio.self, forKey: StudioJSONKey("audio")) ?? StudioAudio()
        overlays = try container.decodeIfPresent(StudioOverlays.self, forKey: StudioJSONKey("overlays")) ?? StudioOverlays()
        captions = try container.decodeIfPresent(StudioCaptions.self, forKey: StudioJSONKey("captions")) ?? StudioCaptions()
        exports = try container.decodeCompactArray("exports", default: [])
        highlights = try container.decodeIfPresent([StudioProjectHighlight].self, forKey: StudioJSONKey("highlights")) ?? []
        extra = try StudioJSON.decodeExtra(from: container, excluding: Self.knownKeys)
        try validateTimeline()
        if plan != nil {
            self = StudioPlanReconciler.reconcile(self)
        }
    }

    func encode(to encoder: Encoder) throws {
        if schemaVersion == 4, timeline == nil {
            throw StudioProjectError.invalidProject("Studio project version 4 requires a timeline.")
        }
        let value = plan == nil ? self : StudioPlanReconciler.reconcile(self)
        try value.validateTimeline()
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(value.extra, to: &container)
        try container.encode(value.schemaVersion, forKey: StudioJSONKey("schemaVersion"))
        try container.encode(value.id, forKey: StudioJSONKey("id"))
        try container.encode(value.name, forKey: StudioJSONKey("name"))
        try container.encodeDate(value.createdAt, forKey: "createdAt")
        try container.encodeDate(value.modifiedAt, forKey: "modifiedAt")
        try container.encodeDate(value.lastOpenedAt, forKey: "lastOpenedAt")
        try container.encode(value.app, forKey: StudioJSONKey("app"))
        try container.encode(value.keepSources, forKey: StudioJSONKey("keepSources"))
        try container.encode(value.sources, forKey: StudioJSONKey("sources"))
        try container.encodeIfPresent(value.mediaSources, forKey: StudioJSONKey("mediaSources"))
        try container.encodeIfPresent(value.overlaySources?.isEmpty == true ? nil : value.overlaySources,
                                       forKey: StudioJSONKey("overlaySources"))
        try container.encodeIfPresent(value.timeline, forKey: StudioJSONKey("timeline"))
        try container.encodeIfPresent(value.plan, forKey: StudioJSONKey("plan"))
        try container.encode(value.canvas, forKey: StudioJSONKey("canvas"))
        try container.encode(value.screen, forKey: StudioJSONKey("screen"))
        try container.encode(value.camera, forKey: StudioJSONKey("camera"))
        try container.encode(value.scenes, forKey: StudioJSONKey("scenes"))
        try container.encode(value.zooms, forKey: StudioJSONKey("zooms"))
        try container.encode(value.edits, forKey: StudioJSONKey("edits"))
        try container.encode(value.audio, forKey: StudioJSONKey("audio"))
        try container.encode(value.overlays, forKey: StudioJSONKey("overlays"))
        try container.encode(value.captions, forKey: StudioJSONKey("captions"))
        try container.encode(value.exports, forKey: StudioJSONKey("exports"))
        if !value.highlights.isEmpty {
            try container.encode(value.highlights, forKey: StudioJSONKey("highlights"))
        }
    }

    private func validateOverlaySources() throws {
        let sources = overlaySources ?? []
        let ids = sources.map(\.id)
        guard Set(ids).count == ids.count,
              sources.allSatisfy({
                  !$0.id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                      && StudioJSON.isPlainFileName($0.file)
                      && $0.width > 0 && $0.height > 0
              }) else {
            throw StudioProjectError.invalidProject("Overlay sources require unique IDs, plain file names, and positive dimensions.")
        }
        guard sources.allSatisfy({ $0.kind == .image || $0.playableDuration != nil }) else {
            throw StudioProjectError.invalidProject("An overlay source must be an image, or a video with a positive duration.")
        }
        let sourcesByID = Dictionary(uniqueKeysWithValues: sources.map { ($0.id, $0) })
        // A stashed take keeps its clips' annotations while it is off the timeline (section 17).
        let clips = (timeline?.clips ?? []) + (plan?.segments ?? []).flatMap(\.takes).flatMap { $0.clips ?? [] }
        let media = (overlays.annotations + clips.flatMap { $0.overlays?.annotations ?? [] })
            .filter { StudioAnnotationKind.isMedia($0.kind) }
        guard sources.isEmpty && media.isEmpty || schemaVersion >= StudioOverlaySource.minimumSchemaVersion else {
            throw StudioProjectError.invalidProject("Image and video overlays require Studio project version 4.")
        }
        for annotation in media {
            guard let source = annotation.mediaSourceId.flatMap({ sourcesByID[$0] }),
                  source.kind?.rawValue == annotation.kind else {
                throw StudioProjectError.invalidProject("Image and video annotations must reference a registered overlay source of their kind.")
            }
            if annotation.kind == StudioAnnotationKind.video, let duration = source.playableDuration,
               !(annotation.mediaStart.isFinite && annotation.mediaStart >= 0 && annotation.mediaStart < duration) {
                throw StudioProjectError.invalidProject("A video annotation must start inside its video.")
            }
        }
    }

    private func validateTimeline() throws {
        try validateOverlaySources()
        try StudioProjectHighlight.validate(self)
        try StudioTimelineSound.validate(self)
        try StudioFinishedCaptionTrack.validate(self)
        guard schemaVersion >= 2 else {
            if plan != nil {
                throw StudioProjectError.invalidProject("A plan requires schema version 2.")
            }

            return
        }
        guard let plan else {
            guard let mediaSources, let timeline else {
                throw StudioProjectError.invalidProject("Schema version 2 requires mediaSources and timeline.clips")
            }
            _ = try StudioTimelineMap(timeline: timeline, sources: mediaSources)
            return
        }
        let sources = mediaSources ?? []
        let clips = timeline?.clips ?? []
        if clips.isEmpty {
            // Relaxed for a plan (section 17.3): no clips and no media are allowed, but the media must still be sound.
            let ids = sources.map(\.id)
            guard Set(ids).count == ids.count,
                  ids.allSatisfy({ !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }),
                  sources.allSatisfy({ $0.kind != .flatVideo || ($0.sources.camera == nil && $0.sources.events == nil) }) else {
                throw StudioProjectError.invalidProject("Media sources require distinct IDs and valid source layers.")
            }
        } else {
            _ = try StudioTimelineMap(timeline: timeline ?? StudioTimeline(), sources: sources)
        }
        try Self.validatePlan(plan, sourceIDs: Set(sources.map(\.id)), clipIDs: Set(clips.map(\.id)))
    }

    /// The plan errors that reconciliation cannot repair (section 17.2).
    private static func validatePlan(_ plan: StudioPlan, sourceIDs: Set<String>, clipIDs: Set<String>) throws {
        var planIDs = Set<String>()
        var stashIDs = Set<String>()
        for segment in plan.segments {
            guard planIDs.insert(segment.id).inserted else {
                throw StudioProjectError.invalidProject("Plan segment and take IDs must be unique across the project.")
            }
            guard segment.highlights.allSatisfy(\.isValid),
                  Set(segment.highlights.map(\.id)).count == segment.highlights.count else {
                throw StudioProjectError.invalidProject("Highlights require distinct IDs and valid source boundaries.")
            }
            for take in segment.takes {
                guard planIDs.insert(take.id).inserted else {
                    throw StudioProjectError.invalidProject("Plan segment and take IDs must be unique across the project.")
                }
                for clip in take.clips ?? [] {
                    guard !clipIDs.contains(clip.id), !sourceIDs.contains(clip.id), stashIDs.insert(clip.id).inserted else {
                        throw StudioProjectError.invalidProject("Stashed clip IDs must be unique across the project.")
                    }
                }
            }
        }
    }

    private static let knownKeys: Set<String> = [
        "schemaVersion", "id", "name", "createdAt", "modifiedAt", "lastOpenedAt", "app",
        "keepSources", "sources", "mediaSources", "overlaySources", "timeline", "plan", "canvas", "screen", "camera", "scenes", "zooms",
        "edits", "audio", "overlays", "captions", "exports", "highlights"
    ]
}

enum StudioMediaSourceKind: String, Codable, Equatable, Sendable {
    case nativeRecording
    case flatVideo
}

struct StudioMediaSource: Codable, Equatable, Sendable {
    var id: String
    var kind: StudioMediaSourceKind
    var sources: StudioSources
    var extra: [String: StudioJSONValue]

    init(id: String, kind: StudioMediaSourceKind, sources: StudioSources, extra: [String: StudioJSONValue] = [:]) {
        self.id = id
        self.kind = kind
        self.sources = sources
        self.extra = extra
    }

    static let takeProjectIDKey = "takeProjectId"

    /// The Studio draft this source was recorded as, for a take added with Record Another Segment.
    /// The draft stays in the Library on its own; this source holds a copy of its media.
    var takeProjectID: String? {
        get {
            guard case .string(let id)? = extra[Self.takeProjectIDKey], StudioProjectStore.isValidProjectID(id) else { return nil }
            return id
        }
        set { extra[Self.takeProjectIDKey] = newValue.map { .string($0) } }
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        guard let id = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("id")) else {
            throw StudioProjectError.invalidProject("Missing required property mediaSources[].id")
        }
        guard let kind = try container.decodeIfPresent(StudioMediaSourceKind.self, forKey: StudioJSONKey("kind")) else {
            throw StudioProjectError.invalidProject("Missing or unsupported mediaSources[].kind")
        }
        guard let sources = try container.decodeIfPresent(StudioSources.self, forKey: StudioJSONKey("sources")) else {
            throw StudioProjectError.invalidProject("Missing required property mediaSources[].sources")
        }
        self.id = id
        self.kind = kind
        self.sources = sources
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "kind", "sources"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(kind, forKey: StudioJSONKey("kind"))
        try container.encode(sources, forKey: StudioJSONKey("sources"))
    }
}

struct StudioOverlaySource: Codable, Equatable, Sendable {
    /// The first project version that may hold image and video overlays (section 6.10 of the project format).
    static let minimumSchemaVersion = 4

    /// What the file is. `image` is the default and is not written.
    enum Kind: String, Codable, Sendable {
        case image
        case video
    }

    var id: String
    /// The written kind, kept as found so that a reader can refuse one it does not know.
    var kindName: String
    var file: String
    var width: Int
    var height: Int
    /// A video's playable seconds. Nil for an image.
    var duration: Double?
    /// Whether a video has a sound track. Reserved for overlay sound: nothing plays it yet.
    var hasAudio: Bool
    var extra: [String: StudioJSONValue]

    var kind: Kind? { Kind(rawValue: kindName) }

    init(id: String, kind: Kind = .image, file: String, width: Int, height: Int,
         duration: Double? = nil, hasAudio: Bool = false, extra: [String: StudioJSONValue] = [:]) {
        self.id = id
        kindName = kind.rawValue
        self.file = file
        self.width = width
        self.height = height
        self.duration = duration
        self.hasAudio = hasAudio
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeString("id", default: "")
        kindName = try container.decodeString("kind", default: Kind.image.rawValue)
        file = try container.decodeString("file", default: "")
        width = try container.decodeInt("width", default: 0)
        height = try container.decodeInt("height", default: 0)
        duration = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("duration"))
        hasAudio = (try? container.decodeIfPresent(Bool.self, forKey: StudioJSONKey("hasAudio"))) == true
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "kind", "file", "width", "height", "duration", "hasAudio"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        if kindName != Kind.image.rawValue {
            try container.encode(kindName, forKey: StudioJSONKey("kind"))
        }
        try container.encode(file, forKey: StudioJSONKey("file"))
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encodeIfPresent(duration, forKey: StudioJSONKey("duration"))
        if hasAudio {
            try container.encode(true, forKey: StudioJSONKey("hasAudio"))
        }
    }

    /// A video's length when it can be played: finite and above zero.
    var playableDuration: Double? {
        guard kind == .video, let duration, duration.isFinite, duration > 0 else { return nil }
        return duration
    }
}

struct StudioTimeline: Codable, Equatable, Sendable {
    var clips: [StudioTimelineClip]
    var audioSources: [StudioAudioSource] = []
    var audioClips: [StudioAudioClip] = []
    var finishedCaptions: StudioFinishedCaptions?
    var extra: [String: StudioJSONValue]

    init(clips: [StudioTimelineClip] = [], extra: [String: StudioJSONValue] = [:]) {
        self.clips = clips
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        clips = try container.decodeCompactArray("clips", default: [])
        audioSources = try container.decodeCompactArray("audioSources", default: [])
        audioClips = try container.decodeCompactArray("audioClips", default: [])
        finishedCaptions = try container.decodeIfPresent(StudioFinishedCaptions.self, forKey: StudioJSONKey("finishedCaptions"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["clips", "audioSources", "audioClips", "finishedCaptions"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(clips, forKey: StudioJSONKey("clips"))
        if !audioSources.isEmpty { try container.encode(audioSources, forKey: StudioJSONKey("audioSources")) }
        if !audioClips.isEmpty { try container.encode(audioClips, forKey: StudioJSONKey("audioClips")) }
        try container.encodeIfPresent(finishedCaptions, forKey: StudioJSONKey("finishedCaptions"))
    }
}

enum StudioClipTransition: String, StudioStringEnum, CaseIterable {
    case cut, fadeThroughBlack, fadeThroughWhite, crossDissolve

    static let defaultValue = Self.cut
}

struct StudioTimelineClip: Codable, Equatable, Sendable {
    var id: String
    var sourceId: String
    var name: String
    var sourceStart: Double
    var sourceEnd: Double
    var transitionIn: StudioClipTransition
    var edits: StudioEdits
    var screen: StudioScreenStyle?
    var camera: StudioCameraStyle?
    var scenes: [StudioScene]?
    var zooms: [StudioZoom]?
    var audio: StudioAudio?
    var overlays: StudioOverlays?
    var captions: StudioCaptions?
    /// The plan segment and take this clip belongs to (section 17.1). Nil when the project has no plan.
    var segmentId: String?
    var takeId: String?
    var extra: [String: StudioJSONValue]

    init(
        id: String,
        sourceId: String,
        name: String = "",
        sourceStart: Double,
        sourceEnd: Double,
        transitionIn: StudioClipTransition = .cut,
        edits: StudioEdits = StudioEdits(),
        screen: StudioScreenStyle? = nil,
        camera: StudioCameraStyle? = nil,
        scenes: [StudioScene]? = nil,
        zooms: [StudioZoom]? = nil,
        audio: StudioAudio? = nil,
        overlays: StudioOverlays? = nil,
        captions: StudioCaptions? = nil,
        segmentId: String? = nil,
        takeId: String? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.id = id
        self.sourceId = sourceId
        self.name = name
        self.sourceStart = sourceStart
        self.sourceEnd = sourceEnd
        self.transitionIn = transitionIn
        self.edits = edits
        self.screen = screen
        self.camera = camera
        self.scenes = scenes
        self.zooms = zooms
        self.audio = audio
        self.overlays = overlays
        self.captions = captions
        self.segmentId = segmentId
        self.takeId = takeId
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        try self.init(decoder: decoder, stashed: false)
    }

    /// A stashed clip (a take's clip that is off the timeline) needs only its ID; reconciling drops it
    /// when its source is gone.
    init(decoder: Decoder, stashed: Bool) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        if stashed {
            id = try container.decodeRequiredID("id", path: "plan.segments[].takes[].clips[].id")
            sourceId = (try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("sourceId"))) ?? ""
        } else {
            guard let id = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("id")),
                  let sourceId = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("sourceId")) else {
                throw StudioProjectError.invalidProject("Timeline clips require id and sourceId")
            }
            self.id = id
            self.sourceId = sourceId
        }
        name = try container.decodeString("name", default: "")
        sourceStart = try container.decodeDouble("sourceStart", default: 0)
        sourceEnd = try container.decodeDouble("sourceEnd", default: 0)
        transitionIn = try container.decodeEnum("transitionIn", default: .cut)
        edits = try container.decodeIfPresent(StudioEdits.self, forKey: StudioJSONKey("edits")) ?? StudioEdits()
        screen = try container.decodeIfPresent(StudioScreenStyle.self, forKey: StudioJSONKey("screen"))
        camera = try container.decodeIfPresent(StudioCameraStyle.self, forKey: StudioJSONKey("camera"))
        scenes = try container.decodeIfPresent([StudioScene].self, forKey: StudioJSONKey("scenes"))
        zooms = try container.decodeIfPresent([StudioZoom].self, forKey: StudioJSONKey("zooms"))
        audio = try container.decodeIfPresent(StudioAudio.self, forKey: StudioJSONKey("audio"))
        overlays = try container.decodeIfPresent(StudioOverlays.self, forKey: StudioJSONKey("overlays"))
        captions = try container.decodeIfPresent(StudioCaptions.self, forKey: StudioJSONKey("captions"))
        let segment = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("segmentId"))
        segmentId = segment?.isEmpty == false ? segment : nil
        let take = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("takeId"))
        takeId = take?.isEmpty == false ? take : nil
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "id", "sourceId", "name", "sourceStart", "sourceEnd", "transitionIn", "edits",
            "screen", "camera", "scenes", "zooms", "audio", "overlays", "captions", "segmentId", "takeId"
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(sourceId, forKey: StudioJSONKey("sourceId"))
        try container.encode(name, forKey: StudioJSONKey("name"))
        try container.encode(sourceStart, forKey: StudioJSONKey("sourceStart"))
        try container.encode(sourceEnd, forKey: StudioJSONKey("sourceEnd"))
        if transitionIn != .cut {
            try container.encode(transitionIn, forKey: StudioJSONKey("transitionIn"))
        }
        try container.encode(edits, forKey: StudioJSONKey("edits"))
        try container.encodeIfPresent(screen, forKey: StudioJSONKey("screen"))
        try container.encodeIfPresent(camera, forKey: StudioJSONKey("camera"))
        try container.encodeIfPresent(scenes, forKey: StudioJSONKey("scenes"))
        try container.encodeIfPresent(zooms, forKey: StudioJSONKey("zooms"))
        try container.encodeIfPresent(audio, forKey: StudioJSONKey("audio"))
        try container.encodeIfPresent(overlays, forKey: StudioJSONKey("overlays"))
        try container.encodeIfPresent(captions, forKey: StudioJSONKey("captions"))
        try container.encodeIfPresent(segmentId, forKey: StudioJSONKey("segmentId"))
        try container.encodeIfPresent(takeId, forKey: StudioJSONKey("takeId"))
    }
}

// MARK: - Sources

struct StudioAppInfo: Codable, Equatable, Sendable {
    var platform: String
    var version: String
    var extra: [String: StudioJSONValue]

    init(platform: String = "macos", version: String = "", extra: [String: StudioJSONValue] = [:]) {
        self.platform = platform
        self.version = version
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        platform = try container.decodeString("platform", default: "macos")
        version = try container.decodeString("version", default: "")
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["platform", "version"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(platform, forKey: StudioJSONKey("platform"))
        try container.encode(version, forKey: StudioJSONKey("version"))
    }
}

struct StudioSources: Codable, Equatable, Sendable {
    var screen: StudioScreenSource
    var camera: StudioCameraSource?
    var events: String?
    var extra: [String: StudioJSONValue]

    init(
        screen: StudioScreenSource = StudioScreenSource(width: 0, height: 0, duration: 0),
        camera: StudioCameraSource? = nil,
        events: String? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.screen = screen
        self.camera = camera
        self.events = events
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        guard let decodedScreen = try container.decodeIfPresent(StudioScreenSource.self, forKey: StudioJSONKey("screen")) else {
            throw StudioProjectError.invalidProject("Missing required property sources.screen")
        }
        screen = decodedScreen
        camera = try container.decodeIfPresent(StudioCameraSource.self, forKey: StudioJSONKey("camera"))
        events = try container.decodeIfPresent(String.self, forKey: StudioJSONKey("events"))
        if let events {
            self.events = try StudioJSON.requirePlainFileName(events, "sources.events")
        }
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["screen", "camera", "events"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(screen, forKey: StudioJSONKey("screen"))
        if let camera = camera {
            try container.encode(camera, forKey: StudioJSONKey("camera"))
        } else {
            try container.encodeNil(forKey: "camera")
        }
        if let events = events {
            try container.encode(events, forKey: StudioJSONKey("events"))
        } else {
            try container.encodeNil(forKey: "events")
        }
    }
}

struct StudioScreenSource: Codable, Equatable, Sendable {
    var file: String
    var width: Int
    var height: Int
    var frameRate: Double
    var duration: Double
    var external: Bool
    var rotationDegrees: Double?

    /// What each sound track of the file holds, in the file's order: `system`, `microphone` or
    /// `mixed` (see `StudioAudioTrackKind`). Nil when it is not known.
    var audioTracks: [String]?
    var moments: [Double]?
    var extra: [String: StudioJSONValue]

    init(
        file: String = "screen.mp4",
        width: Int,
        height: Int,
        frameRate: Double = 30,
        duration: Double,
        external: Bool = false,
        rotationDegrees: Double? = nil,
        audioTracks: [String]? = nil,
        moments: [Double]? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.file = file
        self.width = width
        self.height = height
        self.frameRate = frameRate
        self.duration = duration
        self.external = external
        self.rotationDegrees = rotationDegrees
        self.audioTracks = audioTracks
        self.moments = moments
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        file = try container.decodeString("file", default: "screen.mp4")
        width = try StudioJSON.requirePositive(container.decodeRequiredInt("width"), "sources.screen.width")
        height = try StudioJSON.requirePositive(container.decodeRequiredInt("height"), "sources.screen.height")
        frameRate = try container.decodeDouble("frameRate", default: 30)
        duration = try StudioJSON.requireNonNegative(container.decodeRequiredDouble("duration"), "sources.screen.duration")
        external = try container.decodeBool("external", default: false)
        rotationDegrees = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("rotationDegrees"))
        if !external {
            file = try StudioJSON.requirePlainFileName(file, "sources.screen.file")
        }
        audioTracks = try container.decodeIfPresent([String?].self, forKey: StudioJSONKey("audioTracks"))?.compactMap { $0 }
        moments = try container.decodeIfPresent([Double?].self, forKey: StudioJSONKey("moments"))?.compactMap { $0 }
        extra = try StudioJSON.decodeExtra(
            from: container,
            excluding: ["file", "width", "height", "frameRate", "duration", "external", "rotationDegrees", "audioTracks", "moments"]
        )
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(file, forKey: StudioJSONKey("file"))
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encode(frameRate, forKey: StudioJSONKey("frameRate"))
        try container.encode(duration, forKey: StudioJSONKey("duration"))
        try container.encode(external, forKey: StudioJSONKey("external"))
        try container.encodeIfPresent(rotationDegrees, forKey: StudioJSONKey("rotationDegrees"))
        try container.encodeIfPresent(moments, forKey: StudioJSONKey("moments"))
        if let audioTracks {
            try container.encode(audioTracks, forKey: StudioJSONKey("audioTracks"))
        }
    }
}

struct StudioCameraSource: Codable, Equatable, Sendable {
    var file: String
    var width: Int
    var height: Int
    var duration: Double
    var startOffset: Double
    var extra: [String: StudioJSONValue]

    init(
        file: String = "camera.mp4",
        width: Int,
        height: Int,
        duration: Double,
        startOffset: Double = 0,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.file = file
        self.width = width
        self.height = height
        self.duration = duration
        self.startOffset = startOffset
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        file = try container.decodeString("file", default: "camera.mp4")
        file = try StudioJSON.requirePlainFileName(file, "sources.camera.file")
        width = try StudioJSON.requirePositive(container.decodeRequiredInt("width"), "sources.camera.width")
        height = try StudioJSON.requirePositive(container.decodeRequiredInt("height"), "sources.camera.height")
        duration = try StudioJSON.requireNonNegative(container.decodeRequiredDouble("duration"), "sources.camera.duration")
        startOffset = try container.decodeDouble("startOffset", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["file", "width", "height", "duration", "startOffset"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(file, forKey: StudioJSONKey("file"))
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
        try container.encode(duration, forKey: StudioJSONKey("duration"))
        try container.encode(startOffset, forKey: StudioJSONKey("startOffset"))
    }
}

// MARK: - Styling

struct StudioCanvasSize: Codable, Equatable, Sendable {
    let width: Int
    let height: Int
    var extra: [String: StudioJSONValue] = [:]

    static let fullHD = StudioCanvasSize(width: 1920, height: 1080)!

    init?(width: Int, height: Int) {
        guard Self.validDimension(width), Self.validDimension(height) else { return nil }
        self.width = width
        self.height = height
    }

    private static func validDimension(_ value: Int) -> Bool {
        (2...8192).contains(value) && value.isMultiple(of: 2)
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        let width = try container.decodeRequiredInt("width")
        let height = try container.decodeRequiredInt("height")
        guard let size = Self(width: width, height: height) else {
            throw StudioProjectError.invalidProject("Canvas width and height must be even integers from 2 to 8192.")
        }
        self = size
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["width", "height"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(width, forKey: StudioJSONKey("width"))
        try container.encode(height, forKey: StudioJSONKey("height"))
    }
}

struct StudioCanvas: Codable, Equatable, Sendable {
    var size: StudioCanvasSize?
    var aspect: StudioCanvasAspect
    var padding: Double
    var background: StudioBackground
    /// Colors the Annotate tools give a new annotation. Empty is the built-in styles.
    var markDefaults: StudioMarkDefaults
    var extra: [String: StudioJSONValue]

    init(
        size: StudioCanvasSize? = nil,
        aspect: StudioCanvasAspect = .auto,
        padding: Double = 0.06,
        background: StudioBackground = StudioBackground(),
        markDefaults: StudioMarkDefaults = StudioMarkDefaults(),
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.size = size
        self.aspect = aspect
        self.padding = padding
        self.background = background
        self.markDefaults = markDefaults
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        size = try container.decodeIfPresent(StudioCanvasSize.self, forKey: StudioJSONKey("size"))
        aspect = try container.decodeEnum("aspect", default: .auto)
        padding = try container.decodeDouble("padding", default: 0.06)
        background = try container.decodeIfPresent(StudioBackground.self, forKey: StudioJSONKey("background")) ?? StudioBackground()
        markDefaults = (try? container.decodeIfPresent(StudioMarkDefaults.self, forKey: StudioJSONKey("markDefaults"))) ?? StudioMarkDefaults()
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["size", "aspect", "padding", "background", "markDefaults"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encodeIfPresent(size, forKey: StudioJSONKey("size"))
        try container.encode(aspect, forKey: StudioJSONKey("aspect"))
        try container.encode(padding, forKey: StudioJSONKey("padding"))
        try container.encode(background, forKey: StudioJSONKey("background"))
        if !markDefaults.isEmpty { try container.encode(markDefaults, forKey: StudioJSONKey("markDefaults")) }
    }
}

/// `canvas.markDefaults` (docs/studio-style-format.md): the colors a new annotation starts with,
/// and the fades every new annotation but a redaction starts with.
/// Every value is optional; colors are `#RRGGBB` and anything else reads as not set.
struct StudioMarkDefaults: Codable, Equatable, Sendable {
    var arrow = Arrow()
    var line = Line()
    var pointer = Pointer()
    var shape = Shape()
    var callout = Callout()
    var text = Text()
    /// Seconds, more than 0 and at most `StudioAnnotationFade.maximum`; nil for no fade.
    var fadeIn: Double?
    var fadeOut: Double?
    var extra: [String: StudioJSONValue] = [:]

    var isEmpty: Bool {
        arrow.isEmpty && line.isEmpty && pointer.isEmpty && shape.isEmpty && callout.isEmpty && text.isEmpty
            && Self.clampedFade(fadeIn) == nil && Self.clampedFade(fadeOut) == nil && extra.isEmpty
    }

    struct Arrow: Codable, Equatable, Sendable {
        var fill: String?
        var style: StrokeGradient?
        var strokeGradient: MarkGradient?
        var extra: [String: StudioJSONValue] = [:]

        var isEmpty: Bool { fill == nil && style == nil && strokeGradient == nil && extra.isEmpty }

        init(fill: String? = nil, style: StrokeGradient? = nil, strokeGradient: MarkGradient? = nil, extra: [String: StudioJSONValue] = [:]) {
            self.fill = StudioMarkDefaults.normalizedColor(fill)
            self.style = style
            self.strokeGradient = strokeGradient
            self.extra = extra
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: StudioJSONKey.self)
            fill = StudioMarkDefaults.color(container, "fill")
            style = try? container.decodeIfPresent(StrokeGradient.self, forKey: StudioJSONKey("style"))
            strokeGradient = try? container.decodeIfPresent(MarkGradient.self, forKey: StudioJSONKey("strokeGradient"))
            extra = try StudioJSON.decodeExtra(from: container, excluding: ["fill", "style", "strokeGradient"])
        }

        func encode(to encoder: Encoder) throws {
            var container = encoder.container(keyedBy: StudioJSONKey.self)
            try StudioJSON.encodeExtra(extra, to: &container)
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(fill), forKey: StudioJSONKey("fill"))
            try container.encodeIfPresent(style, forKey: StudioJSONKey("style"))
            try container.encodeIfPresent(strokeGradient, forKey: StudioJSONKey("strokeGradient"))
        }
    }

    /// A line has no head, so it has its own color; with none it takes the arrow's.
    typealias Line = Arrow

    /// A pointer's fill is its ink, and its opacity the share of it that shows.
    struct Pointer: Codable, Equatable, Sendable {
        var fill: String?
        var fillOpacity: Double?
        var extra: [String: StudioJSONValue] = [:]

        var isEmpty: Bool { fill == nil && fillOpacity == nil && extra.isEmpty }

        init(fill: String? = nil, fillOpacity: Double? = nil, extra: [String: StudioJSONValue] = [:]) {
            self.fill = StudioMarkDefaults.normalizedColor(fill)
            self.fillOpacity = StudioMarkDefaults.clampedOpacity(fillOpacity)
            self.extra = extra
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: StudioJSONKey.self)
            fill = StudioMarkDefaults.color(container, "fill")
            fillOpacity = StudioMarkDefaults.opacity(container, "fillOpacity")
            extra = try StudioJSON.decodeExtra(from: container, excluding: ["fill", "fillOpacity"])
        }

        func encode(to encoder: Encoder) throws {
            var container = encoder.container(keyedBy: StudioJSONKey.self)
            try StudioJSON.encodeExtra(extra, to: &container)
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(fill), forKey: StudioJSONKey("fill"))
            try container.encodeIfPresent(StudioMarkDefaults.clampedOpacity(fillOpacity), forKey: StudioJSONKey("fillOpacity"))
        }
    }

    struct Shape: Codable, Equatable, Sendable {
        var fill: String?
        var style: StrokeGradient?
        var strokeGradient: MarkGradient?
        var shapeFill: String?
        var fillGradient: MarkGradient?
        var shapeFillOpacity: Double?
        var extra: [String: StudioJSONValue] = [:]

        var isEmpty: Bool { fill == nil && style == nil && strokeGradient == nil && shapeFill == nil && fillGradient == nil && shapeFillOpacity == nil && extra.isEmpty }

        init(fill: String? = nil, style: StrokeGradient? = nil, strokeGradient: MarkGradient? = nil, shapeFill: String? = nil, fillGradient: MarkGradient? = nil, shapeFillOpacity: Double? = nil, extra: [String: StudioJSONValue] = [:]) {
            self.fill = StudioMarkDefaults.normalizedColor(fill)
            self.style = style
            self.strokeGradient = strokeGradient
            self.shapeFill = StudioMarkDefaults.normalizedColor(shapeFill)
            self.fillGradient = fillGradient
            self.shapeFillOpacity = StudioMarkDefaults.clampedOpacity(shapeFillOpacity)
            self.extra = extra
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: StudioJSONKey.self)
            fill = StudioMarkDefaults.color(container, "fill")
            style = try? container.decodeIfPresent(StrokeGradient.self, forKey: StudioJSONKey("style"))
            strokeGradient = try? container.decodeIfPresent(MarkGradient.self, forKey: StudioJSONKey("strokeGradient"))
            shapeFill = StudioMarkDefaults.color(container, "shapeFill")
            fillGradient = try? container.decodeIfPresent(MarkGradient.self, forKey: StudioJSONKey("fillGradient"))
            shapeFillOpacity = StudioMarkDefaults.opacity(container, "shapeFillOpacity")
            extra = try StudioJSON.decodeExtra(from: container, excluding: ["fill", "style", "strokeGradient", "shapeFill", "fillGradient", "shapeFillOpacity"])
        }

        func encode(to encoder: Encoder) throws {
            var container = encoder.container(keyedBy: StudioJSONKey.self)
            try StudioJSON.encodeExtra(extra, to: &container)
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(fill), forKey: StudioJSONKey("fill"))
            try container.encodeIfPresent(style, forKey: StudioJSONKey("style"))
            try container.encodeIfPresent(strokeGradient, forKey: StudioJSONKey("strokeGradient"))
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(shapeFill), forKey: StudioJSONKey("shapeFill"))
            try container.encodeIfPresent(fillGradient, forKey: StudioJSONKey("fillGradient"))
            try container.encodeIfPresent(StudioMarkDefaults.clampedOpacity(shapeFillOpacity), forKey: StudioJSONKey("shapeFillOpacity"))
        }
    }

    struct Callout: Codable, Equatable, Sendable {
        var fill: String?
        var textColor: String?
        /// The shape a new callout starts with. Anything but rectangle, oval or thought reads as not set.
        var calloutShape: CalloutShape?
        var extra: [String: StudioJSONValue] = [:]

        var isEmpty: Bool { fill == nil && textColor == nil && calloutShape == nil && extra.isEmpty }

        init(fill: String? = nil, textColor: String? = nil, calloutShape: CalloutShape? = nil, extra: [String: StudioJSONValue] = [:]) {
            self.fill = StudioMarkDefaults.normalizedColor(fill)
            self.textColor = StudioMarkDefaults.normalizedColor(textColor)
            self.calloutShape = calloutShape
            self.extra = extra
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: StudioJSONKey.self)
            fill = StudioMarkDefaults.color(container, "fill")
            textColor = StudioMarkDefaults.color(container, "textColor")
            let shape = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("calloutShape"))
            calloutShape = shape.flatMap { CalloutShape(rawValue: $0) }
            extra = try StudioJSON.decodeExtra(from: container, excluding: ["fill", "textColor", "calloutShape"])
        }

        func encode(to encoder: Encoder) throws {
            var container = encoder.container(keyedBy: StudioJSONKey.self)
            try StudioJSON.encodeExtra(extra, to: &container)
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(fill), forKey: StudioJSONKey("fill"))
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(textColor), forKey: StudioJSONKey("textColor"))
            try container.encodeIfPresent(calloutShape?.rawValue, forKey: StudioJSONKey("calloutShape"))
        }
    }

    struct Text: Codable, Equatable, Sendable {
        var fill: String?
        var textColor: String?
        var fillOpacity: Double?
        var extra: [String: StudioJSONValue] = [:]

        var isEmpty: Bool { fill == nil && textColor == nil && fillOpacity == nil && extra.isEmpty }

        init(fill: String? = nil, textColor: String? = nil, fillOpacity: Double? = nil, extra: [String: StudioJSONValue] = [:]) {
            self.fill = StudioMarkDefaults.normalizedColor(fill)
            self.textColor = StudioMarkDefaults.normalizedColor(textColor)
            self.fillOpacity = StudioMarkDefaults.clampedOpacity(fillOpacity)
            self.extra = extra
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: StudioJSONKey.self)
            fill = StudioMarkDefaults.color(container, "fill")
            textColor = StudioMarkDefaults.color(container, "textColor")
            fillOpacity = StudioMarkDefaults.opacity(container, "fillOpacity")
            extra = try StudioJSON.decodeExtra(from: container, excluding: ["fill", "textColor", "fillOpacity"])
        }

        func encode(to encoder: Encoder) throws {
            var container = encoder.container(keyedBy: StudioJSONKey.self)
            try StudioJSON.encodeExtra(extra, to: &container)
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(fill), forKey: StudioJSONKey("fill"))
            try container.encodeIfPresent(StudioMarkDefaults.normalizedColor(textColor), forKey: StudioJSONKey("textColor"))
            try container.encodeIfPresent(StudioMarkDefaults.clampedOpacity(fillOpacity), forKey: StudioJSONKey("fillOpacity"))
        }
    }

    init(
        arrow: Arrow = Arrow(),
        line: Line = Line(),
        pointer: Pointer = Pointer(),
        shape: Shape = Shape(),
        callout: Callout = Callout(),
        text: Text = Text(),
        fadeIn: Double? = nil,
        fadeOut: Double? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.arrow = arrow
        self.line = line
        self.pointer = pointer
        self.shape = shape
        self.callout = callout
        self.text = text
        self.fadeIn = Self.clampedFade(fadeIn)
        self.fadeOut = Self.clampedFade(fadeOut)
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        arrow = (try? container.decodeIfPresent(Arrow.self, forKey: StudioJSONKey("arrow"))) ?? Arrow()
        line = (try? container.decodeIfPresent(Line.self, forKey: StudioJSONKey("line"))) ?? Line()
        pointer = (try? container.decodeIfPresent(Pointer.self, forKey: StudioJSONKey("pointer"))) ?? Pointer()
        shape = (try? container.decodeIfPresent(Shape.self, forKey: StudioJSONKey("shape"))) ?? Shape()
        callout = (try? container.decodeIfPresent(Callout.self, forKey: StudioJSONKey("callout"))) ?? Callout()
        text = (try? container.decodeIfPresent(Text.self, forKey: StudioJSONKey("text"))) ?? Text()
        fadeIn = Self.clampedFade(try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("fadeIn")))
        fadeOut = Self.clampedFade(try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("fadeOut")))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["arrow", "line", "pointer", "shape", "callout", "text", "fadeIn", "fadeOut"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        if !arrow.isEmpty { try container.encode(arrow, forKey: StudioJSONKey("arrow")) }
        if !line.isEmpty { try container.encode(line, forKey: StudioJSONKey("line")) }
        if !pointer.isEmpty { try container.encode(pointer, forKey: StudioJSONKey("pointer")) }
        if !shape.isEmpty { try container.encode(shape, forKey: StudioJSONKey("shape")) }
        if !callout.isEmpty { try container.encode(callout, forKey: StudioJSONKey("callout")) }
        if !text.isEmpty { try container.encode(text, forKey: StudioJSONKey("text")) }
        try container.encodeIfPresent(Self.clampedFade(fadeIn), forKey: StudioJSONKey("fadeIn"))
        try container.encodeIfPresent(Self.clampedFade(fadeOut), forKey: StudioJSONKey("fadeOut"))
    }

    /// A fade in seconds as markDefaults holds it: nil for none (0, a negative number, or one that
    /// is not finite), and at most `StudioAnnotationFade.maximum`.
    static func clampedFade(_ value: Double?) -> Double? {
        guard let value else { return nil }
        let seconds = StudioAnnotationFade.clamped(value)
        return seconds > 0 ? seconds : nil
    }

    /// `#RRGGBB` in uppercase, or nil for anything else, including a color with alpha.
    static func normalizedColor(_ value: String?) -> String? {
        guard let value, value.utf8.count == 7, value.hasPrefix("#"),
              value.dropFirst().allSatisfy({ $0.isASCII && $0.isHexDigit }) else { return nil }
        return value.uppercased()
    }

    static func clampedOpacity(_ value: Double?) -> Double? {
        guard let value, value.isFinite else { return nil }
        return min(max(value, 0), 1)
    }

    fileprivate static func color(_ container: KeyedDecodingContainer<StudioJSONKey>, _ key: String) -> String? {
        normalizedColor(try? container.decodeIfPresent(String.self, forKey: StudioJSONKey(key)))
    }

    fileprivate static func opacity(_ container: KeyedDecodingContainer<StudioJSONKey>, _ key: String) -> Double? {
        clampedOpacity(try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey(key)))
    }
}

struct StudioBackground: Codable, Equatable, Sendable {
    var style: StudioBackgroundStyle
    var preset: String?
    var primary: String
    var secondary: String?
    var gradientDirectionDegrees: Double
    var image: String?
    var extra: [String: StudioJSONValue]

    init(
        style: StudioBackgroundStyle = .gradient,
        preset: String? = "ocean",
        primary: String = "#2687E8",
        secondary: String? = "#2EE0BF",
        gradientDirectionDegrees: Double = 45,
        image: String? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.style = style
        self.preset = preset
        self.primary = primary
        self.secondary = secondary
        self.gradientDirectionDegrees = gradientDirectionDegrees
        self.image = image
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        style = try container.decodeEnum("style", default: .gradient)
        preset = try container.decodeNullableString("preset", default: "ocean")
        primary = try container.decodeString("primary", default: "#2687E8")
        secondary = try container.decodeNullableString("secondary", default: "#2EE0BF")
        gradientDirectionDegrees = try container.decodeDouble("gradientDirectionDegrees", default: 45)
        image = try container.decodeNullableString("image", default: nil)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["style", "preset", "primary", "secondary", "gradientDirectionDegrees", "image"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(style, forKey: StudioJSONKey("style"))
        if let preset = preset { try container.encode(preset, forKey: StudioJSONKey("preset")) } else { try container.encodeNil(forKey: "preset") }
        try container.encode(primary, forKey: StudioJSONKey("primary"))
        if let secondary = secondary { try container.encode(secondary, forKey: StudioJSONKey("secondary")) } else { try container.encodeNil(forKey: "secondary") }
        try container.encode(gradientDirectionDegrees, forKey: StudioJSONKey("gradientDirectionDegrees"))
        if let image = image { try container.encode(image, forKey: StudioJSONKey("image")) } else { try container.encodeNil(forKey: "image") }
    }
}

struct StudioScreenStyle: Codable, Equatable, Sendable {
    var cornerRadius: Double
    var shadow: Double
    var crop: StudioRect?
    var extra: [String: StudioJSONValue]

    init(cornerRadius: Double = 0.02, shadow: Double = 0.5, crop: StudioRect? = nil, extra: [String: StudioJSONValue] = [:]) {
        self.cornerRadius = cornerRadius
        self.shadow = shadow
        self.crop = crop
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        cornerRadius = try container.decodeDouble("cornerRadius", default: 0.02)
        shadow = try container.decodeDouble("shadow", default: 0.5)
        crop = try container.decodeIfPresent(StudioRect.self, forKey: StudioJSONKey("crop"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["cornerRadius", "shadow", "crop"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(cornerRadius, forKey: StudioJSONKey("cornerRadius"))
        try container.encode(shadow, forKey: StudioJSONKey("shadow"))
        if let crop = crop { try container.encode(crop, forKey: StudioJSONKey("crop")) } else { try container.encodeNil(forKey: "crop") }
    }
}

struct StudioCameraStyle: Codable, Equatable, Sendable {
    var shape: StudioCameraShape
    var cornerRadius: Double
    var mirror: Bool
    var borderWidth: Double
    var borderColor: String
    var shadow: Double
    var crop: StudioRect?
    var cutout: StudioCameraCutout
    var extra: [String: StudioJSONValue]

    init(
        shape: StudioCameraShape = .circle,
        cornerRadius: Double = 0.12,
        mirror: Bool = true,
        borderWidth: Double = 0,
        borderColor: String = "#FFFFFF",
        shadow: Double = 0.35,
        crop: StudioRect? = nil,
        cutout: StudioCameraCutout = .none,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.shape = shape
        self.cornerRadius = cornerRadius
        self.mirror = mirror
        self.borderWidth = borderWidth
        self.borderColor = borderColor
        self.shadow = shadow
        self.crop = crop
        self.cutout = cutout
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        shape = try container.decodeEnum("shape", default: .circle)
        cornerRadius = try container.decodeDouble("cornerRadius", default: 0.12)
        mirror = try container.decodeBool("mirror", default: true)
        borderWidth = try container.decodeDouble("borderWidth", default: 0)
        borderColor = try container.decodeString("borderColor", default: "#FFFFFF")
        shadow = try container.decodeDouble("shadow", default: 0.35)
        crop = try container.decodeIfPresent(StudioRect.self, forKey: StudioJSONKey("crop"))
        cutout = try container.decodeEnum("cutout", default: .none)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["shape", "cornerRadius", "mirror", "borderWidth", "borderColor", "shadow", "crop", "cutout"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(shape, forKey: StudioJSONKey("shape"))
        try container.encode(cornerRadius, forKey: StudioJSONKey("cornerRadius"))
        try container.encode(mirror, forKey: StudioJSONKey("mirror"))
        try container.encode(borderWidth, forKey: StudioJSONKey("borderWidth"))
        try container.encode(borderColor, forKey: StudioJSONKey("borderColor"))
        try container.encode(shadow, forKey: StudioJSONKey("shadow"))
        if let crop = crop { try container.encode(crop, forKey: StudioJSONKey("crop")) } else { try container.encodeNil(forKey: "crop") }
        try container.encode(cutout, forKey: StudioJSONKey("cutout"))
    }
}

// MARK: - Timeline

struct StudioScene: Codable, Equatable, Sendable {
    var start: Double
    var layout: StudioLayout
    var bubble: StudioBubble
    var split: StudioSplit
    var transition: StudioTransition
    var extra: [String: StudioJSONValue]

    init(start: Double = 0, layout: StudioLayout = .bubble, bubble: StudioBubble = StudioBubble(), split: StudioSplit = StudioSplit(), transition: StudioTransition = StudioTransition(), extra: [String: StudioJSONValue] = [:]) {
        self.start = start
        self.layout = layout
        self.bubble = bubble
        self.split = split
        self.transition = transition
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        start = try container.decodeDouble("start", default: 0)
        layout = try container.decodeEnum("layout", default: .bubble)
        bubble = try container.decodeIfPresent(StudioBubble.self, forKey: StudioJSONKey("bubble")) ?? StudioBubble()
        split = try container.decodeIfPresent(StudioSplit.self, forKey: StudioJSONKey("split")) ?? StudioSplit()
        transition = try container.decodeIfPresent(StudioTransition.self, forKey: StudioJSONKey("transition")) ?? StudioTransition()
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["start", "layout", "bubble", "split", "transition"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(layout, forKey: StudioJSONKey("layout"))
        try container.encode(bubble, forKey: StudioJSONKey("bubble"))
        try container.encode(split, forKey: StudioJSONKey("split"))
        try container.encode(transition, forKey: StudioJSONKey("transition"))
    }
}

struct StudioBubble: Codable, Equatable, Sendable {
    var anchor: StudioAnchor
    var size: Double
    var offsetX: Double
    var offsetY: Double
    var extra: [String: StudioJSONValue]

    init(anchor: StudioAnchor = .bottomRight, size: Double = 0.24, offsetX: Double = 0, offsetY: Double = 0, extra: [String: StudioJSONValue] = [:]) {
        self.anchor = anchor
        self.size = size
        self.offsetX = offsetX
        self.offsetY = offsetY
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        anchor = try container.decodeEnum("anchor", default: .bottomRight)
        size = try container.decodeDouble("size", default: 0.24)
        offsetX = try container.decodeDouble("offsetX", default: 0)
        offsetY = try container.decodeDouble("offsetY", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["anchor", "size", "offsetX", "offsetY"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(anchor, forKey: StudioJSONKey("anchor"))
        try container.encode(size, forKey: StudioJSONKey("size"))
        try container.encode(offsetX, forKey: StudioJSONKey("offsetX"))
        try container.encode(offsetY, forKey: StudioJSONKey("offsetY"))
    }
}

struct StudioSplit: Codable, Equatable, Sendable {
    var cameraSide: StudioCameraSide
    var cameraFraction: Double
    var extra: [String: StudioJSONValue]

    init(cameraSide: StudioCameraSide = .trailing, cameraFraction: Double = 0.3, extra: [String: StudioJSONValue] = [:]) {
        self.cameraSide = cameraSide
        self.cameraFraction = cameraFraction
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        cameraSide = try container.decodeEnum("cameraSide", default: .trailing)
        cameraFraction = try container.decodeDouble("cameraFraction", default: 0.3)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["cameraSide", "cameraFraction"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(cameraSide, forKey: StudioJSONKey("cameraSide"))
        try container.encode(cameraFraction, forKey: StudioJSONKey("cameraFraction"))
    }
}

struct StudioTransition: Codable, Equatable, Sendable {
    var kind: StudioTransitionKind
    var duration: Double
    var extra: [String: StudioJSONValue]

    init(kind: StudioTransitionKind = .cut, duration: Double = 0.35, extra: [String: StudioJSONValue] = [:]) {
        self.kind = kind
        self.duration = duration
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        kind = try container.decodeEnum("kind", default: .cut)
        duration = try container.decodeDouble("duration", default: 0.35)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["kind", "duration"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(kind, forKey: StudioJSONKey("kind"))
        try container.encode(duration, forKey: StudioJSONKey("duration"))
    }
}

struct StudioZoom: Codable, Equatable, Sendable {
    var start: Double
    var end: Double
    var scale: Double
    var focus: StudioZoomFocus
    var easeIn: Double
    var easeOut: Double
    var origin: StudioZoomOrigin
    var extra: [String: StudioJSONValue]

    init(start: Double = 0, end: Double = 0, scale: Double = 2, focus: StudioZoomFocus = StudioZoomFocus(), easeIn: Double = 0.5, easeOut: Double = 0.5, origin: StudioZoomOrigin = .manual, extra: [String: StudioJSONValue] = [:]) {
        self.start = start
        self.end = end
        self.scale = scale
        self.focus = focus
        self.easeIn = easeIn
        self.easeOut = easeOut
        self.origin = origin
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        scale = try container.decodeDouble("scale", default: 2)
        focus = try container.decodeIfPresent(StudioZoomFocus.self, forKey: StudioJSONKey("focus")) ?? StudioZoomFocus()
        easeIn = try container.decodeDouble("easeIn", default: 0.5)
        easeOut = try container.decodeDouble("easeOut", default: 0.5)
        origin = try container.decodeEnum("origin", default: .manual)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["start", "end", "scale", "focus", "easeIn", "easeOut", "origin"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
        try container.encode(scale, forKey: StudioJSONKey("scale"))
        try container.encode(focus, forKey: StudioJSONKey("focus"))
        try container.encode(easeIn, forKey: StudioJSONKey("easeIn"))
        try container.encode(easeOut, forKey: StudioJSONKey("easeOut"))
        try container.encode(origin, forKey: StudioJSONKey("origin"))
    }
}

struct StudioZoomFocus: Codable, Equatable, Sendable {
    var mode: StudioZoomFocusMode
    var x: Double
    var y: Double
    var extra: [String: StudioJSONValue]

    init(mode: StudioZoomFocusMode = .point, x: Double = 0.5, y: Double = 0.5, extra: [String: StudioJSONValue] = [:]) {
        self.mode = mode
        self.x = x
        self.y = y
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        mode = try container.decodeEnum("mode", default: .point)
        x = try container.decodeDouble("x", default: 0.5)
        y = try container.decodeDouble("y", default: 0.5)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["mode", "x", "y"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(mode, forKey: StudioJSONKey("mode"))
        try container.encode(x, forKey: StudioJSONKey("x"))
        try container.encode(y, forKey: StudioJSONKey("y"))
    }
}

struct StudioEdits: Codable, Equatable, Sendable {
    var trimStart: Double
    var trimEnd: Double?
    var cuts: [StudioTimeRange]
    var speed: [StudioSpeedRange]
    var extra: [String: StudioJSONValue]

    init(trimStart: Double = 0, trimEnd: Double? = nil, cuts: [StudioTimeRange] = [], speed: [StudioSpeedRange] = [], extra: [String: StudioJSONValue] = [:]) {
        self.trimStart = trimStart
        self.trimEnd = trimEnd
        self.cuts = cuts
        self.speed = speed
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        trimStart = try container.decodeDouble("trimStart", default: 0)
        trimEnd = try container.decodeIfPresent(Double.self, forKey: StudioJSONKey("trimEnd"))
        cuts = try container.decodeCompactArray("cuts", default: [])
        speed = try container.decodeCompactArray("speed", default: [])
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["trimStart", "trimEnd", "cuts", "speed"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(trimStart, forKey: StudioJSONKey("trimStart"))
        if let trimEnd = trimEnd { try container.encode(trimEnd, forKey: StudioJSONKey("trimEnd")) } else { try container.encodeNil(forKey: "trimEnd") }
        try container.encode(cuts, forKey: StudioJSONKey("cuts"))
        try container.encode(speed, forKey: StudioJSONKey("speed"))
    }
}

struct StudioTimeRange: Codable, Equatable, Sendable {
    var start: Double
    var end: Double
    var extra: [String: StudioJSONValue]

    init(start: Double = 0, end: Double = 0, extra: [String: StudioJSONValue] = [:]) {
        self.start = start
        self.end = end
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["start", "end"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
    }
}

struct StudioSpeedRange: Codable, Equatable, Sendable {
    var start: Double
    var end: Double
    var rate: Double
    var extra: [String: StudioJSONValue]

    init(start: Double = 0, end: Double = 0, rate: Double = 1, extra: [String: StudioJSONValue] = [:]) {
        self.start = start
        self.end = end
        self.rate = rate
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        rate = try container.decodeDouble("rate", default: 1)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["start", "end", "rate"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
        try container.encode(rate, forKey: StudioJSONKey("rate"))
    }
}

// MARK: - Output Options

struct StudioAudio: Codable, Equatable, Sendable {
    var muted: Bool
    var systemVolume: Double
    var microphoneVolume: Double
    var silences: [StudioTimeRange] = []
    /// How loud the video's sound is as a whole, whatever its tracks hold.
    var volume: Double
    /// Voice cleanup in the mix (section 18.1). Absent until it is first set.
    var cleanup: StudioAudioCleanup?
    var extra: [String: StudioJSONValue]

    init(muted: Bool = false, systemVolume: Double = 1, microphoneVolume: Double = 1, volume: Double = 1, extra: [String: StudioJSONValue] = [:]) {
        self.muted = muted
        self.systemVolume = systemVolume
        self.microphoneVolume = microphoneVolume
        self.volume = volume
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        muted = try container.decodeBool("muted", default: false)
        systemVolume = try container.decodeDouble("systemVolume", default: 1)
        microphoneVolume = try container.decodeDouble("microphoneVolume", default: 1)
        volume = try container.decodeDouble("volume", default: 1)
        silences = try container.decodeCompactArray("silences", default: [])
        cleanup = try container.decodeIfPresent(StudioAudioCleanup.self, forKey: StudioJSONKey("cleanup"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["muted", "systemVolume", "microphoneVolume", "volume", "silences", "cleanup"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        if !silences.isEmpty { try container.encode(silences, forKey: StudioJSONKey("silences")) }
        try container.encodeIfPresent(cleanup, forKey: StudioJSONKey("cleanup"))
        try container.encode(muted, forKey: StudioJSONKey("muted"))
        try container.encode(systemVolume, forKey: StudioJSONKey("systemVolume"))
        try container.encode(microphoneVolume, forKey: StudioJSONKey("microphoneVolume"))
        try container.encode(volume, forKey: StudioJSONKey("volume"))
    }
}

struct StudioOverlays: Codable, Equatable, Sendable {
    var clicks: StudioClickOverlay
    /// The pointer Studio draws over a recording made without it (section 6.11).
    var cursor: StudioCursorOverlay
    var branding: Bool
    /// What is drawn over the picture, bottom first within each group (section 6.10).
    var annotations: [StudioAnnotation]
    var captions: StudioCaptionOverlay
    var extra: [String: StudioJSONValue]

    init(
        clicks: StudioClickOverlay = StudioClickOverlay(),
        cursor: StudioCursorOverlay = StudioCursorOverlay(),
        branding: Bool = false,
        annotations: [StudioAnnotation] = [],
        captions: StudioCaptionOverlay = StudioCaptionOverlay(),
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.clicks = clicks
        self.cursor = cursor
        self.branding = branding
        self.annotations = annotations
        self.captions = captions
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        clicks = try container.decodeIfPresent(StudioClickOverlay.self, forKey: StudioJSONKey("clicks")) ?? StudioClickOverlay()
        cursor = try container.decodeIfPresent(StudioCursorOverlay.self, forKey: StudioJSONKey("cursor")) ?? StudioCursorOverlay()
        branding = try container.decodeBool("branding", default: false)
        annotations = try container.decodeCompactArray("annotations", default: [])
        captions = try container.decodeIfPresent(StudioCaptionOverlay.self, forKey: StudioJSONKey("captions")) ?? StudioCaptionOverlay()
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["clicks", "cursor", "branding", "annotations", "captions"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(clicks, forKey: StudioJSONKey("clicks"))
        try container.encode(cursor, forKey: StudioJSONKey("cursor"))
        try container.encode(branding, forKey: StudioJSONKey("branding"))
        try container.encode(annotations, forKey: StudioJSONKey("annotations"))
        try container.encode(captions, forKey: StudioJSONKey("captions"))
    }
}

/// How captions are drawn into the video (section 15.4 of the project format).
struct StudioCaptionOverlay: Codable, Equatable, Sendable {
    var enabled: Bool
    var size: StudioCaptionSize
    var position: StudioCaptionPosition
    var appearance: StudioCaptionAppearance
    var extra: [String: StudioJSONValue]

    init(
        enabled: Bool = false,
        size: StudioCaptionSize = .medium,
        position: StudioCaptionPosition = .bottom,
        appearance: StudioCaptionAppearance = .classicOutline,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.enabled = enabled
        self.size = size
        self.position = position
        self.appearance = appearance
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        enabled = try container.decodeBool("enabled", default: false)
        size = try container.decodeEnum("size", default: .medium)
        position = try container.decodeEnum("position", default: .bottom)
        appearance = try container.decodeEnum("appearance", default: .classicOutline)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["enabled", "size", "position", "appearance"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(enabled, forKey: StudioJSONKey("enabled"))
        try container.encode(size, forKey: StudioJSONKey("size"))
        try container.encode(position, forKey: StudioJSONKey("position"))
        try container.encode(appearance, forKey: StudioJSONKey("appearance"))
    }
}

// MARK: - Captions

/// The words of a project, in source time (section 15 of the project format).
struct StudioCaptions: Codable, Equatable, Sendable {
    /// The language of the cues as a BCP 47 tag, or nil when that is not known.
    var language: String?
    var cues: [StudioCaptionCue]
    var extra: [String: StudioJSONValue]

    init(language: String? = nil, cues: [StudioCaptionCue] = [], extra: [String: StudioJSONValue] = [:]) {
        self.language = language
        self.cues = cues
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        language = try container.decodeNullableString("language", default: nil)
        cues = try container.decodeCompactArray("cues", default: [])
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["language", "cues"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        // Left out where it is not known.
        try container.encodeIfPresent(language, forKey: StudioJSONKey("language"))
        try container.encode(cues, forKey: StudioJSONKey("cues"))
    }
}

struct StudioCaptionCue: Codable, Equatable, Sendable {
    var id: String
    var start: Double
    var end: Double
    var text: String

    /// When each word of `text` is said. Whoever changes the text empties this, because the words
    /// no longer match it.
    var words: [StudioCaptionWord]
    var extra: [String: StudioJSONValue]

    init(
        id: String = "",
        start: Double = 0,
        end: Double = 0,
        text: String = "",
        words: [StudioCaptionWord] = [],
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.id = id
        self.start = start
        self.end = end
        self.text = text
        self.words = words
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decodeString("id", default: "")
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        text = try container.decodeString("text", default: "")
        words = try container.decodeCompactArray("words", default: [])
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "start", "end", "text", "words"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
        try container.encode(text, forKey: StudioJSONKey("text"))
        try container.encode(words, forKey: StudioJSONKey("words"))
    }
}

struct StudioCaptionWord: Codable, Equatable, Sendable {
    var start: Double
    var end: Double
    var text: String
    var extra: [String: StudioJSONValue]

    init(start: Double = 0, end: Double = 0, text: String = "", extra: [String: StudioJSONValue] = [:]) {
        self.start = start
        self.end = end
        self.text = text
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        start = try container.decodeDouble("start", default: 0)
        end = try container.decodeDouble("end", default: 0)
        text = try container.decodeString("text", default: "")
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["start", "end", "text"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(start, forKey: StudioJSONKey("start"))
        try container.encode(end, forKey: StudioJSONKey("end"))
        try container.encode(text, forKey: StudioJSONKey("text"))
    }
}

struct StudioClickOverlay: Codable, Equatable, Sendable {
    var enabled: Bool
    var color: String
    var size: Double
    var strokeWidth: Double
    var opacity: Double
    var duration: Double
    var style: StudioClickStyle
    var extra: [String: StudioJSONValue]

    init(enabled: Bool = true, color: String = "#0A84FF", size: Double = 40, strokeWidth: Double = 3, opacity: Double = 0.85, duration: Double = 0.45, style: StudioClickStyle = .ring, extra: [String: StudioJSONValue] = [:]) {
        self.enabled = enabled
        self.color = color
        self.size = size
        self.strokeWidth = strokeWidth
        self.opacity = opacity
        self.duration = duration
        self.style = style
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        enabled = try container.decodeBool("enabled", default: true)
        color = try container.decodeString("color", default: "#0A84FF")
        size = try container.decodeDouble("size", default: 40)
        strokeWidth = try container.decodeDouble("strokeWidth", default: 3)
        opacity = try container.decodeDouble("opacity", default: 0.85)
        duration = try container.decodeDouble("duration", default: 0.45)
        // A style that is not a known name, or not text at all, reads as the ring.
        let styleName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("style"))
        style = styleName.flatMap { StudioClickStyle(rawValue: $0) } ?? .ring
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["enabled", "color", "size", "strokeWidth", "opacity", "duration", "style"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(enabled, forKey: StudioJSONKey("enabled"))
        try container.encode(color, forKey: StudioJSONKey("color"))
        try container.encode(size, forKey: StudioJSONKey("size"))
        try container.encode(strokeWidth, forKey: StudioJSONKey("strokeWidth"))
        try container.encode(opacity, forKey: StudioJSONKey("opacity"))
        try container.encode(duration, forKey: StudioJSONKey("duration"))
        if style != .ring { try container.encode(style, forKey: StudioJSONKey("style")) }
    }
}

/// How Studio draws the pointer of a recording made without it (section 6.11 of the project
/// format). The values are stored as written and clamped where they are used.
struct StudioCursorOverlay: Codable, Equatable, Sendable {
    static let defaultClickBounceAmount = 0.35

    var enabled: Bool
    var size: Double
    var clickBounce: Bool
    var clickBounceStyle: StudioClickBounceStyle
    var clickBounceAmount: Double
    var smoothing: Double
    var hideWhenIdle: Bool
    var idleDelay: Double
    var extra: [String: StudioJSONValue]

    init(enabled: Bool = true, size: Double = 1, clickBounce: Bool = false, clickBounceStyle: StudioClickBounceStyle = .pop, clickBounceAmount: Double = StudioCursorOverlay.defaultClickBounceAmount, smoothing: Double = 0.5, hideWhenIdle: Bool = false, idleDelay: Double = 2, extra: [String: StudioJSONValue] = [:]) {
        self.enabled = enabled
        self.size = size
        self.clickBounce = clickBounce
        self.clickBounceStyle = clickBounceStyle
        self.clickBounceAmount = clickBounceAmount
        self.smoothing = smoothing
        self.hideWhenIdle = hideWhenIdle
        self.idleDelay = idleDelay
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        enabled = try container.decodeBool("enabled", default: true)
        size = try container.decodeDouble("size", default: 1)
        clickBounce = try container.decodeBool("clickBounce", default: false)
        // A style that is not a known name, or not text at all, reads as the pop.
        let styleName = try? container.decodeIfPresent(String.self, forKey: StudioJSONKey("clickBounceStyle"))
        clickBounceStyle = styleName.flatMap { StudioClickBounceStyle(rawValue: $0) } ?? .pop
        clickBounceAmount = (try? container.decodeIfPresent(Double.self, forKey: StudioJSONKey("clickBounceAmount"))) ?? Self.defaultClickBounceAmount
        smoothing = try container.decodeDouble("smoothing", default: 0.5)
        hideWhenIdle = try container.decodeBool("hideWhenIdle", default: false)
        idleDelay = try container.decodeDouble("idleDelay", default: 2)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["enabled", "size", "clickBounce", "clickBounceStyle", "clickBounceAmount", "smoothing", "hideWhenIdle", "idleDelay"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(enabled, forKey: StudioJSONKey("enabled"))
        try container.encode(size, forKey: StudioJSONKey("size"))
        try container.encode(smoothing, forKey: StudioJSONKey("smoothing"))
        if clickBounce { try container.encode(true, forKey: StudioJSONKey("clickBounce")) }
        if clickBounceStyle != .pop { try container.encode(clickBounceStyle, forKey: StudioJSONKey("clickBounceStyle")) }
        if clickBounceAmount != Self.defaultClickBounceAmount { try container.encode(clickBounceAmount, forKey: StudioJSONKey("clickBounceAmount")) }
        try container.encode(hideWhenIdle, forKey: StudioJSONKey("hideWhenIdle"))
        try container.encode(idleDelay, forKey: StudioJSONKey("idleDelay"))
    }
}

struct StudioExport: Codable, Equatable, Sendable {
    var path: String
    var exportedAt: Date

    /// How large the video was when it was exported, in bytes, or nil when that is not known.
    /// It tells the video apart from another file that has taken its name since.
    var bytes: Int64?
    var extra: [String: StudioJSONValue]

    init(
        path: String,
        exportedAt: Date = Date(timeIntervalSince1970: 0),
        bytes: Int64? = nil,
        extra: [String: StudioJSONValue] = [:]
    ) {
        self.path = path
        self.exportedAt = exportedAt
        self.bytes = bytes
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        path = try container.decodeString("path", default: "")
        exportedAt = try container.decodeDate("exportedAt")
        bytes = try container.decodeIfPresent(Int64.self, forKey: StudioJSONKey("bytes"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["path", "exportedAt", "bytes"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(path, forKey: StudioJSONKey("path"))
        try container.encodeDate(exportedAt, forKey: "exportedAt")
        // Left out where it is not known.
        try container.encodeIfPresent(bytes, forKey: StudioJSONKey("bytes"))
    }
}

// MARK: - Geometry

struct StudioRect: Codable, Equatable, Sendable {
    var x: Double
    var y: Double
    var width: Double
    var height: Double
    var extra: [String: StudioJSONValue]

    init(x: Double = 0, y: Double = 0, width: Double = 0, height: Double = 0, extra: [String: StudioJSONValue] = [:]) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
        self.extra = extra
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

    var maxX: Double { x + width }
    var maxY: Double { y + height }
}
