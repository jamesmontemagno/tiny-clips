import Foundation

/// Where the edge being dragged on the Studio timeline is, on both of its clocks, so every row can
/// draw the same vertical guide: the selected clip's source time for the editing lanes and the
/// trim bar, and project time for the narration and music rows. A clock the edge is not on is
/// nil, and rows on that clock show no guide.
struct StudioDragGuide: Equatable, Sendable {
    var sourceTime: Double?
    var projectTime: Double?

    /// The guide's time on a row's clock.
    func time(onProjectClock isProject: Bool) -> Double? { isProject ? projectTime : sourceTime }

    /// The time a dragged block's guide is at: the end for its end, otherwise its start.
    static func edge(of part: StudioLaneBlockPart, start: Double, end: Double) -> Double {
        part == .end ? end : start
    }

    /// A guide at a source time of the selected clip. `timeline` is nil for a single recording,
    /// whose project time is its output time of `recording`.
    static func at(sourceTime: Double, timeline: StudioTimelineMap?, clipID: String?, recording: StudioTimeMap?) -> StudioDragGuide? {
        guard sourceTime.isFinite else { return nil }
        let project = clipID.flatMap { timeline?.projectTime(clipID: $0, sourceTime: sourceTime) }
            ?? recording?.sourceToOutput(sourceTime)
        return StudioDragGuide(sourceTime: sourceTime, projectTime: project)
    }

    /// A guide at a project time. The lanes only show it while that time plays from the selected
    /// clip.
    static func at(projectTime: Double, timeline: StudioTimelineMap?, clipID: String?, recording: StudioTimeMap?) -> StudioDragGuide? {
        guard projectTime.isFinite else { return nil }
        let source: Double?
        if let timeline {
            source = clipID.flatMap { timeline.sourceTime(clipID: $0, projectTime: projectTime) }
        } else if let recording, projectTime >= 0, projectTime <= recording.outputDuration {
            source = recording.outputToSource(projectTime)
        } else {
            source = nil
        }
        return StudioDragGuide(sourceTime: source, projectTime: projectTime)
    }
}

extension StudioTimelineClip {
    /// A single-source view for the existing inspectors and compositor. Never persist this as the manifest.
    func resolvedProject(in project: StudioProject, source: StudioMediaSource) -> StudioProject {
        var local = project
        local.schemaVersion = 1
        local.timeline = nil
        local.mediaSources = nil
        local.plan = nil
        local.highlights = []
        local.sources = source.sources
        local.edits = boundedEdits
        local.screen = screen ?? project.screen
        local.camera = camera ?? project.camera
        local.scenes = scenes ?? project.scenes
        local.zooms = zooms ?? project.zooms
        local.audio = audio ?? project.audio
        local.overlays = overlays ?? project.overlays
        local.captions = captions ?? project.captions
        return local
    }

    var boundedEdits: StudioEdits {
        var result = edits
        result.trimStart = max(sourceStart, edits.trimStart)
        result.trimEnd = min(sourceEnd, edits.trimEnd ?? sourceEnd)
        return result
    }
}

struct StudioTimelineMap: Equatable, Sendable {
    struct Join: Equatable, Sendable {
        let kind: StudioClipTransition
        let start: Double
        let end: Double

        init?(kind: StudioClipTransition, previous: Clip?, nextDuration: Double) {
            guard kind != .cut, let previous else { return nil }
            self.kind = kind
            // Reserve at most half of either edited clip for this join. Two joins on
            // a short middle clip can meet, but never need three pictures at once.
            let limit = min(previous.timeMap.outputDuration, nextDuration) / 2
            let boundary = previous.projectEnd
            if kind == .crossDissolve {
                start = boundary - min(0.5, limit)
                end = boundary
            } else {
                let half = min(0.25, limit)
                start = boundary - half
                end = boundary + half
            }
        }
    }

    struct Clip: Equatable, Sendable {
        var id: String
        var sourceId: String
        var projectStart: Double
        var projectEnd: Double
        var sourceStart: Double
        var sourceEnd: Double
        var timeMap: StudioTimeMap
        var entry: Join?
    }

    let clips: [Clip]
    let duration: Double

    init?(project: StudioProject) throws {
        guard project.schemaVersion >= 2, !project.isPlanOnly else { return nil }
        guard let timeline = project.timeline, let sources = project.mediaSources else {
            throw StudioProjectError.invalidProject("The project is missing its clip lane or media.")
        }
        try self.init(timeline: timeline, sources: sources)
    }

    init(timeline: StudioTimeline, sources: [StudioMediaSource]) throws {
        var mapped: [Clip] = []
        let sourceIDs = Set(sources.map(\.id))
        let clipIDs = Set(timeline.clips.map(\.id))
        guard !timeline.clips.isEmpty, sourceIDs.count == sources.count, clipIDs.count == timeline.clips.count,
              sourceIDs.isDisjoint(with: clipIDs),
              sourceIDs.union(clipIDs).allSatisfy({ !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }),
              sources.allSatisfy({ $0.kind != .flatVideo || ($0.sources.camera == nil && $0.sources.events == nil) }) else {
            throw StudioProjectError.invalidProject("A timeline requires at least one clip, distinct IDs, and valid source layers.")
        }
        let sourcesByID = Dictionary(uniqueKeysWithValues: sources.map { ($0.id, $0) })
        for clip in timeline.clips {
            guard clip.sourceStart.isFinite,
                  clip.sourceEnd.isFinite,
                  clip.sourceStart >= 0,
                  clip.sourceEnd > clip.sourceStart,
                  let source = sourcesByID[clip.sourceId] else {
                throw StudioProjectError.invalidProject("Timeline clip has an invalid source range or unknown source")
            }
            let sourceDuration = source.sources.screen.duration
            guard sourceDuration.isFinite, clip.sourceEnd <= sourceDuration else {
                throw StudioProjectError.invalidProject("Timeline clip source range exceeds its source duration")
            }
            let timeMap = StudioTimeMap(sourceDuration: sourceDuration, edits: clip.boundedEdits)
            guard timeMap.outputDuration > 0 else {
                throw StudioProjectError.invalidProject("Timeline clip has no playable duration")
            }
            let entry = Join(kind: clip.transitionIn, previous: mapped.last, nextDuration: timeMap.outputDuration)
            var projectStart = mapped.last?.projectEnd ?? 0
            if let entry, entry.kind == .crossDissolve { projectStart = entry.start }
            let projectEnd = projectStart + timeMap.outputDuration
            guard projectEnd.isFinite, projectEnd > projectStart else {
                throw StudioProjectError.invalidProject("Clip duration cannot be represented on the project timeline.")
            }
            mapped.append(Clip(
                id: clip.id,
                sourceId: clip.sourceId,
                projectStart: projectStart,
                projectEnd: projectEnd,
                sourceStart: timeMap.trimStart,
                sourceEnd: timeMap.trimEnd,
                timeMap: timeMap,
                entry: entry
            ))
        }
        clips = mapped
        duration = mapped.last?.projectEnd ?? 0
    }

    /// Project transport and insertion target the incoming clip during a dissolve.
    /// A clip-local inspector can keep editing the outgoing clip's visible tail.
    func clipIndex(atProjectTime time: Double, preferring id: String? = nil) -> Int? {
        guard time.isFinite else { return nil }
        let clampedTime = min(max(0, time), duration)
        if let id, let index = clips.firstIndex(where: {
            $0.id == id && $0.projectStart <= clampedTime && clampedTime < $0.projectEnd
        }) { return index }
        return clips.lastIndex { $0.projectStart <= clampedTime }
    }

    func sourcePosition(atProjectTime time: Double, preferring id: String? = nil) -> (clipID: String, sourceID: String, sourceTime: Double)? {
        guard let index = clipIndex(atProjectTime: time, preferring: id) else { return nil }
        let clip = clips[index]
        let localOutput = min(max(0, time - clip.projectStart), clip.timeMap.outputDuration)
        return (clip.id, clip.sourceId, clip.timeMap.outputToSource(localOutput))
    }

    func projectTime(clipID: String, sourceTime: Double) -> Double? {
        guard sourceTime.isFinite, let clip = clips.first(where: { $0.id == clipID }) else { return nil }
        return clip.projectStart + clip.timeMap.sourceToOutput(sourceTime)
    }

    /// The selected clip's source time at a project time, or nil when that time is not on the clip.
    func sourceTime(clipID: String, projectTime: Double) -> Double? {
        guard projectTime.isFinite, let clip = clips.first(where: { $0.id == clipID }),
              projectTime >= clip.projectStart, projectTime <= clip.projectEnd else { return nil }
        return clip.timeMap.outputToSource(min(max(0, projectTime - clip.projectStart), clip.timeMap.outputDuration))
    }

    struct Moment: Equatable, Sendable {
        let clipID: String
        let sourceTime: Double
        let projectTime: Double
    }

    /// The clip a single recording's marks belong to: it plays as one clip, which has no ID.
    static let singleRecordingClipID = ""

    /// Kept source intervals are half-open, so a mark at a split belongs to the second clip only.
    func moments(in sources: [StudioMediaSource]) -> [Moment] {
        var bySource: [String: [Double]] = [:]
        for source in sources {
            let marks = Self.playableMarks(of: source.sources.screen)
            if !marks.isEmpty { bySource[source.id] = marks }
        }
        guard !bySource.isEmpty else { return [] }
        var result: [Moment] = []
        for clip in clips {
            guard let marks = bySource[clip.sourceId] else { continue }
            for time in marks where Self.keeps(clip.timeMap, time) {
                result.append(Moment(clipID: clip.id, sourceTime: time,
                                     projectTime: clip.projectStart + clip.timeMap.sourceToOutput(time)))
            }
        }
        // Two clips can overlap during a dissolve.
        return result.sorted { $0.projectTime < $1.projectTime }
    }

    /// The marks of a single recording (a v1 project) that its trim and cuts keep, under
    /// `singleRecordingClipID`. Its project time is its output time.
    static func moments(of screen: StudioScreenSource, timeMap: StudioTimeMap) -> [Moment] {
        playableMarks(of: screen).filter { keeps(timeMap, $0) }.map {
            Moment(clipID: singleRecordingClipID, sourceTime: $0, projectTime: timeMap.sourceToOutput($0))
        }
    }

    private static func playableMarks(of screen: StudioScreenSource) -> [Double] {
        guard let marks = screen.moments, !marks.isEmpty else { return [] }
        return RecordingMoments.playable(marks, videoEnd: screen.duration, frame: 1 / screen.frameRate)
    }

    private static func keeps(_ timeMap: StudioTimeMap, _ time: Double) -> Bool {
        timeMap.segments.contains { $0.start <= time && time < $0.end }
    }

    /// Where the project frame the preview shows, with the playhead at `sourceTime` in clip
    /// `clipID`, starts in that clip's source time, never after the playhead. The player shows
    /// whole frames of the project, and the clip's recording frames need not line up with them:
    /// after a split, a trim, a cut or a speed change, a start on the recording's grid could come
    /// after the frame in view, and an annotation added there would appear a frame later.
    func shownFrameStart(clipID: String, sourceTime: Double, framesPerSecond: Double) -> Double? {
        guard framesPerSecond.isFinite, framesPerSecond > 0,
              let clip = clips.first(where: { $0.id == clipID }),
              let time = projectTime(clipID: clipID, sourceTime: sourceTime) else { return nil }
        let last = max(0, ((duration * framesPerSecond).rounded(.up) - 1) / framesPerSecond)
        let shown = min(max(0, (time * framesPerSecond + 1e-6).rounded(.down) / framesPerSecond), last)
        // As the compositor gives the clip its source time.
        let output = min(max(0, shown - clip.projectStart), clip.timeMap.outputDuration)
        return min(sourceTime, clip.timeMap.outputToSource(output))
    }
}

enum StudioTimelineEditing {
    /// A source view only when a single recording can represent every edit. Never save it over the manifest.
    static func singleRecording(from project: StudioProject) -> StudioProject? {
        if project.schemaVersion == 1 { return project }
        guard project.schemaVersion == 4, project.plan == nil, !project.sources.screen.external,
              let sources = project.mediaSources, sources.count == 1, let source = sources.first,
              source.kind == .nativeRecording, !source.sources.screen.external,
              let timeline = project.timeline, timeline.clips.count == 1, let clip = timeline.clips.first,
              timeline.finishedCaptions == nil, timeline.audioSources.isEmpty, timeline.audioClips.isEmpty,
              clip.sourceId == source.id, clip.sourceStart == 0, clip.sourceEnd == source.sources.screen.duration,
              (clip.audio ?? project.audio).silences.isEmpty else { return nil }

        var local = clip.resolvedProject(in: project, source: source)
        // The full source range adds no trim. Preserve an open-ended trim as such.
        local.edits = clip.edits
        return local
    }

    static func timelineProject(from project: StudioProject) -> StudioProject {
        guard project.schemaVersion < 2 else { return project }
        let sourceID = "source-\(project.id)"
        let clip = StudioTimelineClip(
            id: "clip-\(project.id)",
            sourceId: sourceID,
            name: project.name,
            sourceStart: 0,
            sourceEnd: project.sources.screen.duration,
            edits: project.edits,
            screen: project.screen,
            camera: project.camera,
            scenes: project.scenes,
            zooms: project.zooms,
            audio: project.audio,
            overlays: project.overlays,
            captions: project.captions
        )
        var upgraded = project
        upgraded.schemaVersion = 2
        upgraded.mediaSources = [
            StudioMediaSource(
                id: sourceID,
                kind: project.sources.screen.external ? .flatVideo : .nativeRecording,
                sources: project.sources
            )
        ]
        upgraded.timeline = StudioTimeline(clips: [clip])
        return upgraded
    }

    static func append(_ clip: StudioTimelineClip, to timeline: StudioTimeline) -> StudioTimeline {
        var updated = timeline
        updated.clips.append(clip)
        return updated
    }

    static func insert(_ clip: StudioTimelineClip, at index: Int, into timeline: StudioTimeline) -> StudioTimeline {
        var updated = timeline
        let safeIndex = min(max(0, index), updated.clips.count)
        updated.clips.insert(clip, at: safeIndex)
        return updated
    }

    /// The incoming source is already in `sources`. Inserting inside a clip divides it in the same edit.
    static func insert(_ clip: StudioTimelineClip, atProjectTime time: Double, in timeline: StudioTimeline,
                       sources: [StudioMediaSource]) throws -> StudioTimeline {
        let map = try StudioTimelineMap(timeline: timeline, sources: sources)
        guard time.isFinite, time >= 0, time <= map.duration else {
            throw StudioProjectError.invalidProject("Choose an insertion point inside the project.")
        }
        var result = timeline
        var index = result.clips.count
        if time < map.duration, let target = map.clipIndex(atProjectTime: time) {
            index = target
            if time > map.clips[target].projectStart {
                guard let position = map.sourcePosition(atProjectTime: time),
                      let split = splitClip(id: position.clipID, at: position.sourceTime, in: result) else {
                    throw StudioProjectError.invalidProject("The clip cannot be split at this position.")
                }
                result = split
                index += 1
            }
        }
        result.clips.insert(clip, at: index)
        _ = try StudioTimelineMap(timeline: result, sources: sources)
        return result
    }

    static func moveClip(id: String, to index: Int, in timeline: StudioTimeline) -> StudioTimeline? {
        guard let oldIndex = timeline.clips.firstIndex(where: { $0.id == id }) else { return nil }
        var updated = timeline
        let clip = updated.clips.remove(at: oldIndex)
        updated.clips.insert(clip, at: min(max(0, index), updated.clips.count))
        return updated
    }

    static func setTransition(_ kind: StudioClipTransition, before id: String, in timeline: StudioTimeline) -> StudioTimeline? {
        guard let index = timeline.clips.firstIndex(where: { $0.id == id }), index > 0 else { return nil }
        var updated = timeline
        updated.clips[index].transitionIn = kind
        return updated
    }

    static func removeClip(id: String, from timeline: StudioTimeline) -> StudioTimeline? {
        guard timeline.clips.count > 1, timeline.clips.contains(where: { $0.id == id }) else { return nil }
        var updated = timeline
        updated.clips.removeAll { $0.id == id }
        return updated
    }

    static func trimClip(id: String, toStart start: Double, end: Double, in timeline: StudioTimeline) -> StudioTimeline? {
        guard start.isFinite,
              end.isFinite,
              let index = timeline.clips.firstIndex(where: { $0.id == id }) else { return nil }
        let clip = timeline.clips[index]
        guard start >= clip.sourceStart, end <= clip.sourceEnd, end > start else { return nil }
        var updated = timeline
        updated.clips[index].sourceStart = start
        updated.clips[index].sourceEnd = end
        updated.clips[index].edits = clippedEdits(clip.edits, start: start, end: end)
        guard hasPlayableTime(updated.clips[index]) else { return nil }
        return updated
    }

    static func splitClip(id: String, at sourceTime: Double, in timeline: StudioTimeline) -> StudioTimeline? {
        guard let index = timeline.clips.firstIndex(where: { $0.id == id }) else { return nil }
        let clip = timeline.clips[index]
        guard sourceTime.isFinite, sourceTime > clip.sourceStart, sourceTime < clip.sourceEnd,
              !clip.edits.cuts.contains(where: { sourceTime > $0.start && sourceTime < $0.end }) else { return nil }

        var left = clip
        left.sourceEnd = sourceTime
        left.edits = clippedEdits(clip.edits, start: clip.sourceStart, end: sourceTime)

        var right = clip
        right.id = UUID().uuidString.lowercased()
        right.transitionIn = .cut
        right.sourceStart = sourceTime
        right.edits = clippedEdits(clip.edits, start: sourceTime, end: clip.sourceEnd)
        guard hasPlayableTime(left), hasPlayableTime(right) else { return nil }

        var updated = timeline
        updated.clips.replaceSubrange(index...index, with: [left, right])
        return updated
    }

    private static func hasPlayableTime(_ clip: StudioTimelineClip) -> Bool {
        StudioTimeMap(sourceDuration: clip.sourceEnd, edits: clip.boundedEdits).outputDuration > 0
    }

    private static func clippedEdits(_ edits: StudioEdits, start: Double, end: Double) -> StudioEdits {
        var result = edits
        result.trimStart = max(start, edits.trimStart)
        result.trimEnd = min(end, edits.trimEnd ?? end)
        result.cuts = edits.cuts.compactMap { range in
            let lower = max(start, range.start)
            let upper = min(end, range.end)
            return upper > lower ? StudioTimeRange(start: lower, end: upper, extra: range.extra) : nil
        }
        result.speed = edits.speed.compactMap { range in
            let lower = max(start, range.start)
            let upper = min(end, range.end)
            return upper > lower ? StudioSpeedRange(start: lower, end: upper, rate: range.rate, extra: range.extra) : nil
        }
        return result
    }
}
