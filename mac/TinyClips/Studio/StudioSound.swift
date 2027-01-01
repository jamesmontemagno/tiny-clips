import Foundation

struct StudioAudioSource: Codable, Equatable, Sendable {
    var id: String
    var file: String
    var duration: Double
    var extra: [String: StudioJSONValue] = [:]
}

extension StudioAudioSource {
    func url(in directory: URL) throws -> URL {
        let url = directory.appendingPathComponent(try StudioJSON.requirePlainFileName(file, "narration file"))
        let info = try url.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
        guard info.isRegularFile == true, info.isSymbolicLink == false,
              try directory.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink == false else {
            throw StudioProjectError.invalidProject("Narration must be a regular file in the project folder.")
        }
        return url
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decode(String.self, forKey: StudioJSONKey("id"))
        file = try container.decode(String.self, forKey: StudioJSONKey("file"))
        duration = try container.decode(Double.self, forKey: StudioJSONKey("duration"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "file", "duration"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(file, forKey: StudioJSONKey("file"))
        try container.encode(duration, forKey: StudioJSONKey("duration"))
    }
}

struct StudioAudioClip: Codable, Equatable, Sendable, Identifiable {
    var id: String
    var sourceId: String
    var name: String = ""
    var projectStart: Double = 0
    var sourceStart: Double = 0
    var sourceEnd: Double
    var volume: Double = 1
    var muted: Bool = false
    /// Voice cleanup in the mix (section 18.1). Absent until it is first set.
    var cleanup: StudioVoiceCleanup?
    /// Present only on background music (section 18.2). Older readers play it as narration.
    var music: StudioMusicSettings?
    var extra: [String: StudioJSONValue] = [:]

    var projectEnd: Double { projectStart + (sourceEnd - sourceStart) }
    var isMusic: Bool { music != nil }
}

/// Fades of a music clip, in seconds of the edited video. Zero is no fade.
struct StudioMusicSettings: Codable, Equatable, Sendable {
    var fadeIn: Double = 0
    var fadeOut: Double = 0
    var extra: [String: StudioJSONValue] = [:]

    init(fadeIn: Double = 0, fadeOut: Double = 0) {
        self.fadeIn = fadeIn
        self.fadeOut = fadeOut
    }

    var isValid: Bool { fadeIn.isFinite && fadeOut.isFinite && fadeIn >= 0 && fadeOut >= 0 }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        fadeIn = try container.decodeDouble("fadeIn", default: 0)
        fadeOut = try container.decodeDouble("fadeOut", default: 0)
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["fadeIn", "fadeOut"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(fadeIn, forKey: StudioJSONKey("fadeIn"))
        try container.encode(fadeOut, forKey: StudioJSONKey("fadeOut"))
    }
}

extension StudioAudioClip {
    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decode(String.self, forKey: StudioJSONKey("id"))
        sourceId = try container.decode(String.self, forKey: StudioJSONKey("sourceId"))
        name = try container.decodeString("name", default: "")
        projectStart = try container.decodeDouble("projectStart", default: 0)
        sourceStart = try container.decodeDouble("sourceStart", default: 0)
        sourceEnd = try container.decode(Double.self, forKey: StudioJSONKey("sourceEnd"))
        volume = try container.decodeDouble("volume", default: 1)
        muted = try container.decodeBool("muted", default: false)
        cleanup = try container.decodeIfPresent(StudioVoiceCleanup.self, forKey: StudioJSONKey("cleanup"))
        music = try container.decodeIfPresent(StudioMusicSettings.self, forKey: StudioJSONKey("music"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: [
            "id", "sourceId", "name", "projectStart", "sourceStart", "sourceEnd", "volume", "muted", "cleanup", "music"
        ])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(sourceId, forKey: StudioJSONKey("sourceId"))
        try container.encode(name, forKey: StudioJSONKey("name"))
        try container.encode(projectStart, forKey: StudioJSONKey("projectStart"))
        try container.encode(sourceStart, forKey: StudioJSONKey("sourceStart"))
        try container.encode(sourceEnd, forKey: StudioJSONKey("sourceEnd"))
        try container.encode(volume, forKey: StudioJSONKey("volume"))
        try container.encode(muted, forKey: StudioJSONKey("muted"))
        try container.encodeIfPresent(cleanup, forKey: StudioJSONKey("cleanup"))
        try container.encodeIfPresent(music, forKey: StudioJSONKey("music"))
    }
}

enum StudioTimelineSound {
    static func validate(_ project: StudioProject) throws {
        guard project.audio.silences.isEmpty else {
            throw StudioProjectError.invalidProject("A silence must belong to a video clip.")
        }
        let timeline = project.timeline ?? StudioTimeline()
        let stashed = (project.plan?.segments ?? []).flatMap(\.takes).flatMap { $0.clips ?? [] }
        let videos = timeline.clips + stashed
        guard project.schemaVersion >= 3 else {
            if !timeline.audioSources.isEmpty || !timeline.audioClips.isEmpty || videos.contains(where: { $0.audio?.silences.isEmpty == false }) {
                throw StudioProjectError.invalidProject("Narration and silences require Studio project version 3.")
            }
            return
        }
        var ids = Set<String>()
        var durations: [String: Double] = [:]
        var files = Set<String>()
        for media in project.mediaSources ?? [] {
            ids.insert(media.id)
            durations[media.id] = media.sources.screen.duration
            if case .string(let name) = media.extra["recordingBackgroundImage"] { files.insert(name.lowercased()) }
        }
        for source in [project.sources] + (project.mediaSources ?? []).map(\.sources) {
            files.insert(source.screen.file.lowercased())
            if let name = source.camera?.file { files.insert(name.lowercased()) }
            if let name = source.events { files.insert(name.lowercased()) }
        }
        if let name = project.canvas.background.image { files.insert(name.lowercased()) }
        for clip in videos {
            ids.insert(clip.id)
            for range in clip.audio?.silences ?? [] {
                guard let duration = durations[clip.sourceId], validInterval(range.start, range.end, duration) else {
                    throw StudioProjectError.invalidProject("A silence must be a non-empty interval inside the original recording.")
                }
            }
        }
        durations.removeAll()
        for source in timeline.audioSources {
            guard !source.id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, ids.insert(source.id).inserted,
                  source.duration.isFinite, source.duration > 0 else {
                throw StudioProjectError.invalidProject("Narration sources require distinct IDs and a positive duration.")
            }
            let name = source.file
            guard name.count > 14, name.hasPrefix("narration-"), name.hasSuffix(".wav"),
                  name.dropFirst(10).dropLast(4).allSatisfy({ $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-") }),
                  files.insert(name.lowercased()).inserted else {
                throw StudioProjectError.invalidProject("Each narration source needs its own project-relative narration-*.wav file.")
            }
            durations[source.id] = source.duration
        }
        for clip in timeline.audioClips {
            guard !clip.id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, ids.insert(clip.id).inserted,
                  let duration = durations[clip.sourceId], validInterval(clip.sourceStart, clip.sourceEnd, duration),
                  clip.projectEnd.isFinite, clip.projectStart >= 0, clip.projectEnd > clip.projectStart,
                  clip.volume.isFinite, (0...1).contains(clip.volume) else {
                throw StudioProjectError.invalidProject("Invalid narration ID, source, timing or volume.")
            }
            if let music = clip.music, !music.isValid {
                throw StudioProjectError.invalidProject("Music fades must be zero or more seconds.")
            }
        }
    }

    /// Subtract the union of the muted ranges without moving the sound on either side.
    static func audible(_ start: Double, _ end: Double, silences: [StudioTimeRange]) -> [StudioTimeRange] {
        var ranges: [StudioTimeRange] = []
        var cursor = start
        for silence in silences.sorted(by: { $0.start < $1.start }) {
            if silence.start >= end { break }
            if silence.start > cursor { ranges.append(StudioTimeRange(start: cursor, end: silence.start)) }
            cursor = max(cursor, silence.end)
        }
        if cursor < end { ranges.append(StudioTimeRange(start: cursor, end: end)) }
        return ranges
    }

    static func rows(_ clips: [StudioAudioClip], forDisplay: Bool = false) -> [[StudioAudioClip]] {
        // Composition tracks still require strictly non-overlapping clips.
        let adjacencyTolerance = forDisplay ? 1e-9 : 0
        var rows: [[StudioAudioClip]] = []
        for clip in clips.sorted(by: { $0.projectStart < $1.projectStart }) {
            if let row = rows.firstIndex(where: { ($0.last?.projectEnd ?? 0) - clip.projectStart <= adjacencyTolerance }) {
                rows[row].append(clip)
            } else {
                rows.append([clip])
            }
        }
        return rows
    }

    // Only interactive edits use the tenth-second grid. Reading, undo and automation keep exact source times.
    private static func tenth(_ time: Double) -> Double { (time * 10).rounded() / 10 }
    private static func latestStart(_ end: Double) -> Double { max(0, (floor(end * 10 + 1e-9) - 1) / 10) }

    static func silence(at playhead: Double, duration: Double) -> StudioTimeRange {
        let start = min(max(0, tenth(playhead)), latestStart(duration))
        return StudioTimeRange(start: start, end: min(duration, tenth(start + 1)))
    }

    static func silenceTiming(_ range: StudioTimeRange, part: StudioLaneBlockPart, time: Double, duration: Double) -> StudioTimeRange {
        if time == (part == .end ? range.end : range.start) { return range }
        var result = range
        switch part {
        case .start:
            result.start = min(max(0, tenth(time)), latestStart(range.end))
        case .end:
            let earliest = (ceil(range.start * 10 - 1e-9) + 1) / 10
            result.end = time >= duration ? duration : min(duration, max(earliest, tenth(time)))
        case .body:
            let length = range.end - range.start
            let last = duration - length
            if time >= last || tenth(time) >= last {
                result.start = last
                result.end = duration
            } else {
                result.start = max(0, tenth(time))
                result.end = result.start + length
            }
        }
        return result
    }

    private static func validInterval(_ start: Double, _ end: Double, _ duration: Double) -> Bool {
        start.isFinite && end.isFinite && start >= 0 && end > start && end <= duration
    }

    private static func requirePlacement(_ project: StudioProject, _ start: Double, kind: String = "narration") throws {
        guard start.isFinite, start >= 0, let map = try StudioTimelineMap(project: project), start < map.duration else {
            throw StudioProjectError.invalidProject("Place the \(kind) before the end of the video.")
        }
    }

    // MARK: Music (section 18.2)

    /// How loud new music starts, so it sits under speech.
    static let musicVolume = 0.25

    /// Where a new music clip starts: right after the music that ends last, so tracks play back to
    /// back, or at the playhead when that is the end of the video or past it, or else at the start.
    static func nextMusicStart(_ project: StudioProject, playhead: Double) -> Double {
        let duration = (try? StudioTimelineMap(project: project))?.duration ?? 0
        let music = (project.timeline?.audioClips ?? []).filter(\.isMusic)
        let after = music.map(\.projectEnd).max() ?? 0
        if after < duration { return after }
        return playhead.isFinite && playhead >= 0 && playhead < duration ? playhead : 0
    }

    /// The fades a music clip plays with, ending where the clip or the video ends. Fades that would
    /// overlap are shortened in proportion; the stored lengths stay for later edits.
    static func musicFades(_ clip: StudioAudioClip, videoDuration: Double) -> (fadeIn: Double, fadeOut: Double) {
        guard let music = clip.music else { return (0, 0) }
        let length = max(0, min(clip.projectEnd, videoDuration) - clip.projectStart)
        let total = music.fadeIn + music.fadeOut
        if total <= length || total <= 0 { return (music.fadeIn, music.fadeOut) }
        let scale = length / total
        return (music.fadeIn * scale, music.fadeOut * scale)
    }

    /// The fade gain, 0 to 1 and not counting volume, of a clip at an edited-video time.
    static func musicGain(_ clip: StudioAudioClip, at time: Double, videoDuration: Double) -> Double {
        let fades = musicFades(clip, videoDuration: videoDuration)
        let end = min(clip.projectEnd, videoDuration)
        var gain = 1.0
        if fades.fadeIn > 0 { gain = min(gain, (time - clip.projectStart) / fades.fadeIn) }
        if fades.fadeOut > 0 { gain = min(gain, (end - time) / fades.fadeOut) }
        return min(1, max(0, gain))
    }

    static func addMusic(_ project: StudioProject, source: StudioAudioSource, name: String, start: Double) throws -> StudioProject {
        try requirePlacement(project, start, kind: "music")
        var result = project
        result.schemaVersion = max(3, result.schemaVersion)
        result.timeline?.audioSources.append(source)
        result.timeline?.audioClips.append(StudioAudioClip(id: UUID().uuidString.lowercased(), sourceId: source.id,
                                                          name: name, projectStart: start, sourceEnd: source.duration,
                                                          volume: musicVolume, music: StudioMusicSettings()))
        try validate(result)
        return result
    }

    /// Plays all of a new file in place of a music clip's file, from the same start and with the same
    /// level, mute and fades. The old file stays in the project so Undo can bring it back.
    static func replaceMusic(_ project: StudioProject, clipID: String, source: StudioAudioSource, name: String) throws -> StudioProject {
        guard var timeline = project.timeline else { throw StudioProjectError.invalidProject("The project needs a video timeline.") }
        guard let index = timeline.audioClips.firstIndex(where: { $0.id == clipID && $0.isMusic }) else {
            throw StudioProjectError.invalidProject("No such music.")
        }
        timeline.audioSources.append(source)
        timeline.audioClips[index].sourceId = source.id
        timeline.audioClips[index].name = name
        timeline.audioClips[index].sourceStart = 0
        timeline.audioClips[index].sourceEnd = source.duration
        var result = project
        result.timeline = timeline
        try validate(result)
        return result
    }

    static func editMusic(_ project: StudioProject, clipID: String, fadeIn: Double? = nil, fadeOut: Double? = nil) throws -> StudioProject {
        guard var timeline = project.timeline else { throw StudioProjectError.invalidProject("The project needs a video timeline.") }
        guard let index = timeline.audioClips.firstIndex(where: { $0.id == clipID && $0.isMusic }),
              var music = timeline.audioClips[index].music else {
            throw StudioProjectError.invalidProject("No such music.")
        }
        if let fadeIn { music.fadeIn = fadeIn }
        if let fadeOut { music.fadeOut = fadeOut }
        guard music.isValid else { throw StudioProjectError.invalidProject("Music fades must be zero or more seconds.") }
        timeline.audioClips[index].music = music
        var result = project
        result.timeline = timeline
        try validate(result)
        return result
    }

    static func add(_ project: StudioProject, source: StudioAudioSource, name: String, start: Double) throws -> StudioProject {
        try requirePlacement(project, start)
        var result = project
        result.schemaVersion = max(3, result.schemaVersion)
        result.timeline?.audioSources.append(source)
        result.timeline?.audioClips.append(StudioAudioClip(id: UUID().uuidString.lowercased(), sourceId: source.id,
                                                          name: name, projectStart: start, sourceEnd: source.duration))
        try validate(result)
        return result
    }

    /// `voiceCleanup` replaces the microphone cleanup of a video clip or the cleanup of a narration;
    /// `systemCleanup` replaces the cleanup of a video clip's computer or mixed sound.
    static func edit(_ project: StudioProject, clipID: String, muted: Bool? = nil, volume: Double? = nil,
                     silences: [StudioTimeRange]? = nil, projectStart: Double? = nil, sourceStart: Double? = nil,
                     sourceEnd: Double? = nil, voiceCleanup: StudioVoiceCleanup? = nil,
                     systemCleanup: StudioVoiceCleanup? = nil, remove: Bool = false) throws -> StudioProject {
        let hasTiming = projectStart != nil || sourceStart != nil || sourceEnd != nil
        let hasCleanup = voiceCleanup != nil || systemCleanup != nil
        guard remove != (muted != nil || volume != nil || silences != nil || hasTiming || hasCleanup) else {
            throw StudioProjectError.invalidProject("Supply audio edits or remove a narration, not both.")
        }
        if let volume, !volume.isFinite || !(0...1).contains(volume) {
            throw StudioProjectError.invalidProject("Volume must be between 0 and 1.")
        }
        for cleanup in [voiceCleanup, systemCleanup].compactMap({ $0 }) {
            guard StudioVoiceCleanup.isValidStrength(cleanup.noiseStrength), StudioVoiceCleanup.isValidStrength(cleanup.levelStrength) else {
                throw StudioProjectError.invalidProject("Voice cleanup strengths must be between 0 and 1.")
            }
        }
        guard var timeline = project.timeline else { throw StudioProjectError.invalidProject("The project needs a video timeline.") }
        if let index = timeline.audioClips.firstIndex(where: { $0.id == clipID }) {
            guard silences == nil else { throw StudioProjectError.invalidProject("Silences apply to original video audio only.") }
            guard systemCleanup == nil else { throw StudioProjectError.invalidProject("Computer audio cleanup applies to video clips only.") }
            if let projectStart, projectStart != timeline.audioClips[index].projectStart {
                try requirePlacement(project, projectStart, kind: timeline.audioClips[index].isMusic ? "music" : "narration")
                timeline.audioClips[index].projectStart = projectStart
            }
            if let sourceStart { timeline.audioClips[index].sourceStart = sourceStart }
            if let sourceEnd { timeline.audioClips[index].sourceEnd = sourceEnd }
            if let volume { timeline.audioClips[index].volume = volume }
            if let muted { timeline.audioClips[index].muted = muted }
            if let voiceCleanup { timeline.audioClips[index].cleanup = voiceCleanup }
            if remove { timeline.audioClips.remove(at: index) }
        } else {
            guard let index = timeline.clips.firstIndex(where: { $0.id == clipID }) else {
                throw StudioProjectError.invalidProject("No such audio or video clip.")
            }
            guard !remove, !hasTiming else { throw StudioProjectError.invalidProject("Audio timing and removal apply to narration only.") }
            var audio = timeline.clips[index].audio ?? project.audio
            if let muted { audio.muted = muted }
            if let volume { audio.volume = volume }
            if let silences { audio.silences = silences }
            if hasCleanup {
                var cleanup = audio.cleanup ?? StudioAudioCleanup()
                if let voiceCleanup { cleanup.microphone = voiceCleanup }
                if let systemCleanup { cleanup.system = systemCleanup }
                audio.cleanup = cleanup
            }
            timeline.clips[index].audio = audio
        }
        var result = project
        if silences?.isEmpty == false { result.schemaVersion = max(3, result.schemaVersion) }
        result.timeline = timeline
        try validate(result)
        return result
    }
}

// MARK: - Sound

/// What a sound track of the screen recording holds (`sources.screen.audioTracks`).
enum StudioAudioTrackKind: String, Sendable {
    /// The computer's sound.
    case system
    case microphone
    /// Both in one track, or a track nothing is known about.
    case mixed
}

/// How loud each sound track of the screen recording is in the video (section 7 of the project
/// format). Muting is not part of it: a muted project has no sound at all.
enum StudioSound {
    /// What each of the file's sound tracks holds. Every track counts as mixed when the project
    /// does not say, or when it lists another number of tracks than the file has, because a list
    /// like that cannot be matched to the tracks.
    static func trackKinds(project: StudioProject, trackCount: Int) -> [StudioAudioTrackKind] {
        let count = max(0, trackCount)
        guard let listed = project.sources.screen.audioTracks, listed.count == count else {
            return Array(repeating: .mixed, count: count)
        }
        return listed.map { StudioAudioTrackKind(rawValue: $0) ?? .mixed }
    }

    /// The gain of each of the file's sound tracks, from 0 (silent) to 1 (as recorded): the
    /// volume of what the track holds, times the volume of the video's sound as a whole
    /// (`audio.volume`). A track that holds everything has only the second.
    static func trackGains(project: StudioProject, trackCount: Int) -> [Double] {
        let whole = volume(project.audio.volume)
        return trackKinds(project: project, trackCount: trackCount).map { kind in
            switch kind {
            case .system:
                return volume(project.audio.systemVolume) * whole
            case .microphone:
                return volume(project.audio.microphoneVolume) * whole
            case .mixed:
                return whole
            }
        }
    }

    /// The tracks that speech is listened for in: the microphone when there is one, because what
    /// the computer played is not what was said, and otherwise all of them.
    static func speechTrackIndexes(project: StudioProject, trackCount: Int) -> [Int] {
        let kinds = trackKinds(project: project, trackCount: trackCount)
        let microphones = kinds.indices.filter { kinds[$0] == .microphone }
        return microphones.isEmpty ? Array(kinds.indices) : microphones
    }

    /// Whether an export adds the sound tracks together itself: when there is more than one, so
    /// that the video has one sound track, and when one is not at the volume it was recorded
    /// at. A single track as recorded is copied as it is.
    static func exportIsMixed(trackGains: [Double], soundTracksInVideo: Int) -> Bool {
        soundTracksInVideo > 1 || (soundTracksInVideo == 1 && trackGains.contains { $0 != 1 })
    }

    /// A stored volume as it is used: between 0 and 1, and 1 when it is not a number.
    static func volume(_ value: Double) -> Double {
        guard !value.isNaN else { return 1 }
        return min(1, max(0, value))
    }
}
