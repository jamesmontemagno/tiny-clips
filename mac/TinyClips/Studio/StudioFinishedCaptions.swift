import CryptoKit
import Foundation

/// One reviewed transcript in edited project seconds, independent of the source transcripts.
struct StudioFinishedCaptions: Equatable, Sendable {
    var active = false
    var language: String?
    var cues: [StudioCaptionCue] = []
    var overlay = StudioCaptionOverlay()
    var reviewedMix: String
    var extra: [String: StudioJSONValue] = [:]
}

extension StudioFinishedCaptions: Codable {
    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        active = try container.decode(Bool.self, forKey: StudioJSONKey("active"))
        language = try container.decodeNullableString("language", default: nil)
        cues = try container.decodeCompactArray("cues", default: [])
        overlay = try container.decodeIfPresent(StudioCaptionOverlay.self, forKey: StudioJSONKey("overlay")) ?? StudioCaptionOverlay()
        reviewedMix = try container.decode(String.self, forKey: StudioJSONKey("reviewedMix"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["active", "language", "cues", "overlay", "reviewedMix"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(active, forKey: StudioJSONKey("active"))
        try container.encodeIfPresent(language, forKey: StudioJSONKey("language"))
        try container.encode(cues, forKey: StudioJSONKey("cues"))
        try container.encode(overlay, forKey: StudioJSONKey("overlay"))
        try container.encode(reviewedMix, forKey: StudioJSONKey("reviewedMix"))
    }
}

enum StudioFinishedCaptionTrack {
    static let reviewMessage = "Audio changed — review captions or export without captions in Studio."

    static func validate(_ project: StudioProject) throws {
        guard let track = project.timeline?.finishedCaptions else { return }
        guard project.schemaVersion == 4 else {
            throw StudioProjectError.invalidProject("Finished captions require Studio project version 4 and a timeline.")
        }
        guard track.reviewedMix.utf8.count == 69, track.reviewedMix.hasPrefix("mix1:"),
              track.reviewedMix.utf8.dropFirst(5).allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else {
            throw StudioProjectError.invalidProject("Invalid finished caption mix fingerprint.")
        }
        // A shorter cut must not drop corrections beyond its new end. Clip at output, not on load.
        for cue in track.cues {
            guard cue.start.isFinite, cue.end.isFinite, cue.start >= 0, cue.end > cue.start,
                  cue.words.allSatisfy({ $0.start.isFinite && $0.end.isFinite && $0.start >= 0 && $0.end >= $0.start }) else {
                throw StudioProjectError.invalidProject("Invalid finished caption or word timing.")
            }
        }
    }

    /// Use the same one-clip identity for a v1 review as for its later authorized, owned copy.
    static func fingerprint(_ manifest: StudioProject) throws -> String {
        let project = StudioTimelineEditing.timelineProject(from: manifest)
        guard let map = try StudioTimelineMap(project: project), let timeline = project.timeline else {
            throw StudioProjectError.invalidProject("Add a recording before captioning the finished video.")
        }
        let sources = Dictionary(uniqueKeysWithValues: (project.mediaSources ?? []).map { ($0.id, $0) })
        // Section 19: counted UTF-8 and little-endian binary64, not locale- or serializer-dependent JSON.
        var bytes = Data()
        func count(_ value: Int) {
            withUnsafeBytes(of: UInt32(value).littleEndian) { bytes.append(contentsOf: $0) }
        }
        func id(_ text: String) {
            count(text.utf8.count)
            bytes.append(contentsOf: text.utf8)
        }
        func number(_ value: Double) {
            withUnsafeBytes(of: (value == 0 ? 0.0 : value).bitPattern.littleEndian) { bytes.append(contentsOf: $0) }
        }
        // Section 19.1 item 4, only present while cleanup is on, so a mix without it keeps its hash.
        var cleaned = Data()
        var cleanedCount = 0
        func cleanup(_ value: StudioVoiceCleanup?, _ header: () -> Void) {
            guard let value, value.isActive else { return }
            let body = bytes
            bytes = Data()
            header()
            bytes.append(value.reduceNoise ? 1 : 0)
            bytes.append(value.levelVoice ? 1 : 0)
            if value.reduceNoise { number(value.noiseStrength) }
            if value.levelVoice { number(value.levelStrength) }
            cleaned.append(bytes)
            cleanedCount += 1
            bytes = body
        }
        number(map.duration)
        count(map.clips.count)
        for (clipIndex, (span, clip)) in zip(map.clips, timeline.clips).enumerated() {
            guard let source = sources[clip.sourceId] else {
                throw StudioProjectError.invalidProject("A caption source is missing from the timeline.")
            }
            let local = clip.resolvedProject(in: project, source: source)
            id(clip.sourceId)
            id(clip.takeId ?? "")
            // Project spans encode the overlap of a dissolve. A fade through a color has no audio effect.
            number(span.projectStart)
            number(span.projectEnd)
            bytes.append(local.audio.muted ? 1 : 0)
            let tracks = max(1, source.sources.screen.audioTracks?.count ?? 0)
            count(tracks)
            for gain in StudioSound.trackGains(project: local, trackCount: tracks) {
                number(local.audio.muted ? 0 : gain)
            }
            if !local.audio.muted {
                for (trackIndex, kind) in StudioSound.trackKinds(project: local, trackCount: tracks).enumerated() {
                    cleanup(local.audio.cleanup?.cleanup(for: kind)) {
                        bytes.append(0)
                        count(clipIndex)
                        count(trackIndex)
                    }
                }
            }
            count(span.timeMap.pieces.count)
            for piece in span.timeMap.pieces {
                number(piece.start)
                number(piece.end)
                number(piece.rate)
                let audible = piece.rate == 1 && !local.audio.muted
                    ? StudioTimelineSound.audible(piece.start, piece.end, silences: local.audio.silences) : []
                count(audible.count)
                for part in audible {
                    number(part.start)
                    number(part.end)
                }
            }
        }
        let voices = timeline.audioClips.filter { $0.projectStart < map.duration }
        count(voices.count)
        for (voiceIndex, voice) in voices.enumerated() {
            if !voice.muted {
                cleanup(voice.cleanup) {
                    bytes.append(1)
                    count(voiceIndex)
                }
            }
            id(voice.sourceId)
            number(voice.projectStart)
            number(voice.sourceStart)
            number(min(voice.sourceEnd, voice.sourceStart + (map.duration - voice.projectStart)))
            bytes.append(voice.muted ? 1 : 0)
            number(voice.muted ? 0 : voice.volume)
        }
        if cleanedCount > 0 {
            count(cleanedCount)
            bytes.append(cleaned)
        }
        // Item 5 (section 19.1): the effective fades of audible music, only when any is faded,
        // so a project without them hashes as before.
        let fades: [(index: Int, fadeIn: Double, fadeOut: Double)] = voices.enumerated().compactMap { index, voice in
            guard !voice.muted, voice.isMusic else { return nil }
            let fades = StudioTimelineSound.musicFades(voice, videoDuration: map.duration)
            return fades.fadeIn > 0 || fades.fadeOut > 0 ? (index, fades.fadeIn, fades.fadeOut) : nil
        }
        if !fades.isEmpty {
            bytes.append(2)
            count(fades.count)
            for fade in fades {
                count(fade.index)
                number(fade.fadeIn)
                number(fade.fadeOut)
            }
        }
        return "mix1:" + SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
    }

    static func isStale(_ project: StudioProject) -> Bool {
        guard let track = project.timeline?.finishedCaptions else { return false }
        return (try? fingerprint(project)) != track.reviewedMix
    }

    static func wouldDrawStale(_ project: StudioProject) -> Bool {
        guard let track = project.timeline?.finishedCaptions, track.active, track.overlay.enabled else { return false }
        return isStale(project)
    }

    static func omittingForMovie(_ project: StudioProject) -> StudioProject {
        guard project.timeline?.finishedCaptions?.active == true else { return project }
        var copy = project
        copy.timeline?.finishedCaptions?.overlay.enabled = false
        return copy
    }

    static func applying(to project: StudioProject, language: String?, cues: [StudioCaptionCue], reviewedMix: String) throws -> StudioProject {
        guard project.schemaVersion >= 2, project.timeline?.clips.isEmpty == false,
              project.mediaSources?.contains(where: { $0.sources.screen.external }) == false,
              try fingerprint(project) == reviewedMix else {
            throw StudioProjectError.invalidProject("The video or its audio changed. Review the finished video again.")
        }
        var track = project.timeline?.finishedCaptions ?? StudioFinishedCaptions(reviewedMix: reviewedMix)
        track.active = true
        track.language = language
        track.cues = cues.inTimeOrder()
        track.reviewedMix = reviewedMix
        var result = project
        result.schemaVersion = 4
        result.timeline?.finishedCaptions = track
        try validate(result)
        guard !StudioCaptionResolver.resolve(project: result).isEmpty else {
            throw StudioProjectError.invalidProject("There are no usable captions within the finished video.")
        }
        return result
    }
}
