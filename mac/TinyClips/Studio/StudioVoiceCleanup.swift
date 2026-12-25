import Foundation

/// On-device voice cleanup for one sound (section 18.1 of the project format). Processing happens
/// only in the mix: the recording and narration files are never changed.
struct StudioVoiceCleanup: Codable, Equatable, Sendable {
    static let defaultStrength = 0.5
    /// The hello feature that says `studio.timeline.audio` takes voiceCleanup and systemCleanup.
    static let automationFeature = "studio.voiceCleanup.v1"

    var reduceNoise = false
    var noiseStrength = Self.defaultStrength
    var levelVoice = false
    var levelStrength = Self.defaultStrength
    var extra: [String: StudioJSONValue] = [:]

    init(reduceNoise: Bool = false, noiseStrength: Double = Self.defaultStrength,
         levelVoice: Bool = false, levelStrength: Double = Self.defaultStrength) {
        self.reduceNoise = reduceNoise
        self.noiseStrength = noiseStrength
        self.levelVoice = levelVoice
        self.levelStrength = levelStrength
    }

    var isActive: Bool { reduceNoise || levelVoice }

    static func isValidStrength(_ value: Double) -> Bool { value.isFinite && (0...1).contains(value) }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        reduceNoise = try container.decodeBool("reduceNoise", default: false)
        noiseStrength = try container.decodeDouble("noiseStrength", default: Self.defaultStrength)
        levelVoice = try container.decodeBool("levelVoice", default: false)
        levelStrength = try container.decodeDouble("levelStrength", default: Self.defaultStrength)
        guard Self.isValidStrength(noiseStrength), Self.isValidStrength(levelStrength) else {
            throw StudioProjectError.invalidProject("Voice cleanup strengths must be between 0 and 1.")
        }
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["reduceNoise", "noiseStrength", "levelVoice", "levelStrength"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(reduceNoise, forKey: StudioJSONKey("reduceNoise"))
        try container.encode(noiseStrength, forKey: StudioJSONKey("noiseStrength"))
        try container.encode(levelVoice, forKey: StudioJSONKey("levelVoice"))
        try container.encode(levelStrength, forKey: StudioJSONKey("levelStrength"))
    }
}

/// Which of a recording's sounds a cleanup applies to. The microphone is the usual target; the
/// computer's sound, or a single track that may hold it, is only cleaned when chosen explicitly.
enum StudioAudioCleanupTarget: String, CaseIterable, Sendable {
    case microphone
    case system
}

/// Voice cleanup for a video clip's original sound, by kind of track.
struct StudioAudioCleanup: Codable, Equatable, Sendable {
    var microphone: StudioVoiceCleanup?
    var system: StudioVoiceCleanup?
    var extra: [String: StudioJSONValue] = [:]

    init(microphone: StudioVoiceCleanup? = nil, system: StudioVoiceCleanup? = nil) {
        self.microphone = microphone
        self.system = system
    }

    subscript(target: StudioAudioCleanupTarget) -> StudioVoiceCleanup? {
        get { target == .microphone ? microphone : system }
        set { if target == .microphone { microphone = newValue } else { system = newValue } }
    }

    /// The cleanup for a track of this kind. A mixed track may hold the computer's sound, so it
    /// follows the system setting rather than the microphone's.
    func cleanup(for kind: StudioAudioTrackKind) -> StudioVoiceCleanup? {
        kind == .microphone ? microphone : system
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        microphone = try container.decodeIfPresent(StudioVoiceCleanup.self, forKey: StudioJSONKey("microphone"))
        system = try container.decodeIfPresent(StudioVoiceCleanup.self, forKey: StudioJSONKey("system"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["microphone", "system"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encodeIfPresent(microphone, forKey: StudioJSONKey("microphone"))
        try container.encodeIfPresent(system, forKey: StudioJSONKey("system"))
    }
}
