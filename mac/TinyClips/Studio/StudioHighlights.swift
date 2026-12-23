import Foundation

// MARK: - Project highlights (section 20)

/// A named range of the finished video, kept at the project's root (studio-project-format.md
/// section 20). Its ends are anchors on timeline clips, as a step highlight's are, so trimming and
/// cutting elsewhere does not move it.
struct StudioProjectHighlight: Codable, Equatable, Sendable, Identifiable {
    typealias Anchor = StudioPlanHighlight.Anchor

    /// The version a project needs to keep highlights.
    static let minimumSchemaVersion = 4

    var id: String
    var name: String
    var start: Anchor
    var end: Anchor
    var extra: [String: StudioJSONValue]

    init(id: String, name: String, start: Anchor, end: Anchor, extra: [String: StudioJSONValue] = [:]) {
        self.id = id
        self.name = name
        self.start = start
        self.end = end
        self.extra = extra
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: StudioJSONKey.self)
        id = try container.decode(String.self, forKey: StudioJSONKey("id"))
        name = try container.decode(String.self, forKey: StudioJSONKey("name"))
        start = try container.decode(Anchor.self, forKey: StudioJSONKey("in"))
        end = try container.decode(Anchor.self, forKey: StudioJSONKey("out"))
        extra = try StudioJSON.decodeExtra(from: container, excluding: ["id", "name", "in", "out"])
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: StudioJSONKey.self)
        try StudioJSON.encodeExtra(extra, to: &container)
        try container.encode(id, forKey: StudioJSONKey("id"))
        try container.encode(name, forKey: StudioJSONKey("name"))
        try container.encode(start, forKey: StudioJSONKey("in"))
        try container.encode(end, forKey: StudioJSONKey("out"))
    }

    var isValid: Bool {
        [id, name, start.clipId, end.clipId].allSatisfy {
            !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        } && [start.sourceTime, end.sourceTime].allSatisfy { $0.isFinite && $0 >= 0 }
    }

    /// The rules of section 20 that make a project invalid. A highlight that no longer resolves
    /// is not one of them: it needs review.
    static func validate(_ project: StudioProject) throws {
        guard !project.highlights.isEmpty else { return }
        guard project.schemaVersion >= minimumSchemaVersion else {
            throw StudioProjectError.invalidProject("Project highlights require Studio project version 4.")
        }
        guard project.highlights.allSatisfy(\.isValid),
              Set(project.highlights.map(\.id)).count == project.highlights.count else {
            throw StudioProjectError.invalidProject("Project highlights require distinct IDs, names, and valid In and Out anchors.")
        }
    }
}

// MARK: - Anchors

/// Turns a time on a timeline into the anchor a highlight keeps, and back. Project highlights use
/// the full timeline; step highlights use the step's own (section 17.8 and 20).
enum StudioHighlightAnchors {
    /// The anchor a finished time `time` becomes. In takes the incoming picture of a dissolve and
    /// the first frame after a cut; Out takes the end of what played before.
    static func anchor(at time: Double, in map: StudioTimelineMap, isStart: Bool) -> StudioPlanHighlight.Anchor? {
        guard time.isFinite else { return nil }
        guard let clip = map.clips.last(where: {
            isStart ? $0.projectStart <= time && time < $0.projectEnd
                    : $0.projectStart < time && time <= $0.projectEnd
        }) else { return nil }
        let local = time == clip.projectEnd ? clip.timeMap.outputDuration : time - clip.projectStart
        return sourceTime(atOutput: local, in: clip.timeMap, isStart: isStart).map { .init(clipId: clip.id, sourceTime: $0) }
    }

    /// The source time `local` seconds into a clip's edited output. In takes the first frame
    /// after a cut; Out takes the end of the kept piece before it, which the inverse map would
    /// not choose.
    static func sourceTime(atOutput local: Double, in timeMap: StudioTimeMap, isStart: Bool) -> Double? {
        guard local.isFinite else { return nil }
        if isStart { return timeMap.outputToSource(local) }
        var elapsed = 0.0
        for piece in timeMap.pieces {
            let end = elapsed + piece.outputDuration
            if local <= end {
                return min(piece.end, piece.start + (local - elapsed) * piece.rate)
            }
            elapsed = end
        }
        return nil
    }

    /// Where an anchor is on `map`, or nil when its clip is gone or its time is cut away. In is
    /// inclusive at the start of a kept piece; Out is inclusive at its end.
    static func resolve(_ anchor: StudioPlanHighlight.Anchor, in map: StudioTimelineMap, isStart: Bool) -> Double? {
        guard anchor.sourceTime.isFinite,
              let clip = map.clips.first(where: { $0.id == anchor.clipId }),
              clip.timeMap.segments.contains(where: { segment in
                  isStart ? segment.start <= anchor.sourceTime && anchor.sourceTime < segment.end
                          : segment.start < anchor.sourceTime && anchor.sourceTime <= segment.end
              }) else { return nil }
        return min(clip.projectStart + clip.timeMap.sourceToOutput(anchor.sourceTime), clip.projectEnd)
    }

    /// The range two anchors mark on `map`, or nil when it needs review.
    static func range(
        start: StudioPlanHighlight.Anchor, end: StudioPlanHighlight.Anchor, in map: StudioTimelineMap
    ) -> Range<Double>? {
        guard let lower = resolve(start, in: map, isStart: true),
              let upper = resolve(end, in: map, isStart: false),
              lower < upper else { return nil }
        return lower..<upper
    }
}

// MARK: - Highlights on the timeline

/// Which highlight: one of the project's, or one of a plan step's.
struct StudioHighlightKey: Hashable, Sendable {
    /// The step's segment, or nil for a project highlight.
    var segmentID: String?
    var id: String
}

/// A highlight as the Highlights lane, the highlight bar and agents show it, in finished-video time.
struct StudioHighlightItem: Equatable, Sendable, Identifiable {
    var key: StudioHighlightKey
    var name: String
    /// A, B, C… for project highlights by stored order; a step's number for its highlights.
    var tag: String
    /// The highlight's place among all of them, for its color.
    var order: Int
    /// The take a step highlight is bound to; nil for a project highlight.
    var takeID: String?
    /// The range in finished-video seconds, or nil when it needs review.
    var range: Range<Double>?
    /// Where a step highlight must stay: its step, in finished-video seconds. The whole video
    /// for a project highlight.
    var bounds: Range<Double>?
    /// The stored ends, which show where a highlight that needs review was.
    var startAnchor: StudioPlanHighlight.Anchor
    var endAnchor: StudioPlanHighlight.Anchor

    var id: StudioHighlightKey { key }
    var isStep: Bool { key.segmentID != nil }
    var needsReview: Bool { range == nil }
    var duration: Double { range.map { $0.upperBound - $0.lowerBound } ?? 0 }
}

enum StudioHighlights {
    /// The longest a GIF made from a highlight can be, and how long a default range is.
    static let defaultMaximumLength = 30.0

    /// A, B, … Z, AA, AB, … for the project highlight at `index`.
    static func tag(forIndex index: Int) -> String {
        guard index >= 0 else { return "" }
        var number = index + 1
        var letters: [Character] = []
        while number > 0 {
            let remainder = (number - 1) % 26
            letters.append(Character(UnicodeScalar(65 + remainder)!))
            number = (number - 1) / 26
        }
        return String(letters.reversed())
    }

    /// "Highlight N" with the smallest N that no name in `existing` already has.
    static func nextName(existing: [String]) -> String {
        let taken = Set(existing.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) })
        var number = 1
        while taken.contains("Highlight \(number)") { number += 1 }
        return "Highlight \(number)"
    }

    /// Every name a new highlight must not repeat.
    static func names(in project: StudioProject) -> [String] {
        project.highlights.map(\.name) + (project.plan?.segments ?? []).flatMap { $0.highlights.map(\.name) }
    }

    /// The range a highlight gets when none is given: the scene under the playhead, in finished
    /// time, at most `maximum` long, starting at the playhead unless that leaves it shorter. A
    /// scene shorter than one frame gives the whole clip.
    static func defaultRange(
        sceneStart: Double, sceneEnd: Double, playhead: Double,
        frame: Double = 0, clipStart: Double? = nil, clipEnd: Double? = nil,
        maximum: Double = defaultMaximumLength
    ) -> Range<Double>? {
        let start = max(sceneStart, min(playhead, sceneEnd - maximum))
        let end = min(sceneEnd, start + maximum)
        if end - start >= max(frame, 1e-9) { return start..<end }
        guard let clipStart, let clipEnd, clipEnd > clipStart else { return nil }
        return clipStart..<min(clipEnd, clipStart + maximum)
    }

    /// The default range on a timeline, with the playhead at finished time `playhead`: the scene
    /// of the clip there, in finished time. Scenes are kept in the clip's source time. Set In at
    /// Playhead, with no highlight selected, starts the range at the playhead and ends it with the
    /// scene.
    static func defaultRange(
        in project: StudioProject, map: StudioTimelineMap, playhead: Double, frame: Double,
        startingAtPlayhead: Bool = false
    ) -> Range<Double>? {
        guard let index = map.clipIndex(atProjectTime: playhead),
              let scene = sceneRange(in: project, map: map, clipIndex: index, playhead: playhead) else { return nil }
        let clip = map.clips[index]
        let sceneStart = startingAtPlayhead ? min(max(scene.lowerBound, playhead), scene.upperBound) : scene.lowerBound
        return defaultRange(sceneStart: sceneStart, sceneEnd: scene.upperBound, playhead: playhead,
                            frame: frame, clipStart: clip.projectStart, clipEnd: clip.projectEnd)
    }

    /// The range Set Out at Playhead gives a new highlight: it ends at the playhead and starts
    /// with the scene, at most `maximum` earlier. Too short, it starts `maximum` before the
    /// playhead; still too short, it is one frame long from its start.
    static func rangeEnding(
        sceneStart: Double, playhead: Double, frame: Double, duration: Double,
        maximum: Double = defaultMaximumLength
    ) -> Range<Double>? {
        let minimum = max(frame, 1e-9)
        var start = max(sceneStart, playhead - maximum)
        if playhead - start < minimum { start = max(0, playhead - maximum) }
        if playhead - start >= minimum { return start..<playhead }
        let end = min(duration, start + minimum)
        return end > start ? start..<end : nil
    }

    /// `rangeEnding` on a timeline, with the playhead at finished time `playhead`. The scene is
    /// the one playing up to the playhead, so a playhead on a join ends the clip before it.
    static func rangeEnding(
        in project: StudioProject, map: StudioTimelineMap, playhead: Double, frame: Double,
        maximum: Double = defaultMaximumLength
    ) -> Range<Double>? {
        let time = min(max(0, playhead), map.duration)
        guard let index = map.clips.lastIndex(where: { $0.projectStart < time }) ?? map.clipIndex(atProjectTime: time),
              let scene = sceneRange(in: project, map: map, clipIndex: index, playhead: time) else { return nil }
        return rangeEnding(sceneStart: scene.lowerBound, playhead: time, frame: frame, duration: map.duration, maximum: maximum)
    }

    /// The scene of clip `index` that plays at finished time `playhead`, in finished time and
    /// inside the clip as trimmed. Scenes are kept in the clip's source time.
    private static func sceneRange(
        in project: StudioProject, map: StudioTimelineMap, clipIndex index: Int, playhead: Double
    ) -> ClosedRange<Double>? {
        guard let timeline = project.timeline, timeline.clips.indices.contains(index),
              map.clips.indices.contains(index) else { return nil }
        let clip = map.clips[index]
        let scenes = timeline.clips[index].scenes ?? project.scenes
        let local = min(max(0, playhead - clip.projectStart), clip.timeMap.outputDuration)
        let source = clip.timeMap.outputToSource(local)
        var sceneStart = clip.projectStart
        var sceneEnd = clip.projectEnd
        let starts = scenes.map(\.start).filter { $0.isFinite }.sorted()
        if let from = starts.last(where: { $0 <= source }) {
            sceneStart = max(clip.projectStart, clip.projectStart + clip.timeMap.sourceToOutput(from))
        }
        if let to = starts.first(where: { $0 > source }) {
            sceneEnd = min(clip.projectEnd, clip.projectStart + clip.timeMap.sourceToOutput(to))
        }
        return sceneStart...max(sceneStart, sceneEnd)
    }

    /// Where a highlight shows on the Highlights lane of a clip, in that clip's source time: the
    /// part of its finished range the clip plays. A highlight that needs review shows from
    /// whichever of its stored ends are on the clip. Nil when none of it is on the clip.
    static func band(for item: StudioHighlightItem, on clip: StudioTimelineMap.Clip) -> StudioHighlightBand? {
        let tolerance = 1e-6
        if let range = item.range {
            let lower = max(range.lowerBound, clip.projectStart)
            let upper = min(range.upperBound, clip.projectEnd)
            guard upper > lower,
                  let start = StudioHighlightAnchors.sourceTime(atOutput: lower - clip.projectStart, in: clip.timeMap, isStart: true),
                  let end = StudioHighlightAnchors.sourceTime(atOutput: upper - clip.projectStart, in: clip.timeMap, isStart: false),
                  end > start else { return nil }
            return StudioHighlightBand(item: item, sourceStart: start, sourceEnd: end,
                                       continuesBefore: range.lowerBound < clip.projectStart - tolerance,
                                       continuesAfter: range.upperBound > clip.projectEnd + tolerance)
        }
        let startHere = item.startAnchor.clipId == clip.id && item.startAnchor.sourceTime.isFinite
        let endHere = item.endAnchor.clipId == clip.id && item.endAnchor.sourceTime.isFinite
        guard startHere || endHere else { return nil }
        var start = clip.sourceStart
        var end = clip.sourceEnd
        if startHere { start = min(max(item.startAnchor.sourceTime, clip.sourceStart), clip.sourceEnd) }
        if endHere { end = min(max(item.endAnchor.sourceTime, clip.sourceStart), clip.sourceEnd) }
        // Out before In: show the stretch between them, still marked as needing review.
        if end < start { swap(&start, &end) }
        guard end > start else { return nil }
        return StudioHighlightBand(item: item, sourceStart: start, sourceEnd: end,
                                   continuesBefore: !startHere, continuesAfter: !endHere)
    }

    /// A project highlight marking `range` on `map`, keeping what `existing` holds that this app
    /// does not know. Nil when the range is not inside the video or is empty.
    static func makeProjectHighlight(
        id: String, name: String, range: Range<Double>, in map: StudioTimelineMap,
        existing: StudioProjectHighlight? = nil
    ) -> StudioProjectHighlight? {
        guard range.lowerBound.isFinite, range.upperBound.isFinite, range.lowerBound >= 0,
              range.upperBound <= map.duration + 1e-9, !range.isEmpty,
              var start = StudioHighlightAnchors.anchor(at: range.lowerBound, in: map, isStart: true),
              var end = StudioHighlightAnchors.anchor(at: min(range.upperBound, map.duration), in: map, isStart: false) else {
            return nil
        }
        if let existing {
            if existing.start.clipId == start.clipId { start.extra = existing.start.extra }
            if existing.end.clipId == end.clipId { end.extra = existing.end.extra }
        }
        let highlight = StudioProjectHighlight(
            id: id, name: name.trimmingCharacters(in: .whitespacesAndNewlines),
            start: start, end: end, extra: existing?.extra ?? [:]
        )
        return highlight.isValid ? highlight : nil
    }

    /// Every highlight of the project, project highlights first, then each step's.
    static func items(in project: StudioProject, map known: StudioTimelineMap? = nil) -> [StudioHighlightItem] {
        var result: [StudioHighlightItem] = []
        let map = known ?? (try? StudioTimelineMap(project: project)) ?? nil
        let whole = map.map { 0..<$0.duration }
        for (index, highlight) in project.highlights.enumerated() {
            result.append(StudioHighlightItem(
                key: StudioHighlightKey(segmentID: nil, id: highlight.id),
                name: highlight.name,
                tag: tag(forIndex: index),
                order: result.count,
                takeID: nil,
                range: map.flatMap { StudioHighlightAnchors.range(start: highlight.start, end: highlight.end, in: $0) },
                bounds: whole,
                startAnchor: highlight.start,
                endAnchor: highlight.end
            ))
        }
        for (number, segment) in (project.plan?.segments ?? []).enumerated() where !segment.highlights.isEmpty {
            let step = StudioSegmentExport.find(project, segmentID: segment.id)
            for highlight in segment.highlights {
                let range = step.flatMap { step in
                    StudioSegmentExport.highlightRange(step, highlight: highlight).map {
                        ($0.lowerBound + step.origin)..<($0.upperBound + step.origin)
                    }
                }
                result.append(StudioHighlightItem(
                    key: StudioHighlightKey(segmentID: segment.id, id: highlight.id),
                    name: highlight.name,
                    tag: "\(number + 1)",
                    order: result.count,
                    takeID: highlight.takeId,
                    range: range,
                    bounds: step.map { $0.origin..<($0.origin + $0.duration) },
                    startAnchor: highlight.start,
                    endAnchor: highlight.end
                ))
            }
        }
        return result
    }

    /// The step-relative range Fix proposes for a step highlight that needs review: the end that
    /// still resolves is kept and the other is moved inside the step; a highlight from another
    /// take gets the same offsets in the step's current take. Nil when there is nothing to go on.
    static func fixedStepRange(_ project: StudioProject, segmentID: String, highlight: StudioPlanHighlight) -> Range<Double>? {
        guard let step = StudioSegmentExport.find(project, segmentID: segmentID),
              let map = try? StudioTimelineMap(project: step.project) else { return nil }
        let duration = step.duration
        let start = StudioHighlightAnchors.resolve(highlight.start, in: map, isStart: true)
        let end = StudioHighlightAnchors.resolve(highlight.end, in: map, isStart: false)
        var proposed: Range<Double>?
        switch (start, end) {
        case let (start?, end?):
            proposed = end > start ? start..<end : start..<duration
        case let (start?, nil):
            proposed = start..<duration
        case let (nil, end?):
            proposed = 0..<end
        case (nil, nil):
            proposed = offsets(of: highlight, in: project, segmentID: segmentID)
        }
        guard let proposed else { return nil }
        let lower = min(max(0, proposed.lowerBound), duration)
        let upper = min(max(lower, proposed.upperBound), duration)
        return upper > lower ? lower..<upper : nil
    }

    /// Where a highlight was in its own take, which is off the timeline, from the take's start.
    private static func offsets(of highlight: StudioPlanHighlight, in project: StudioProject, segmentID: String) -> Range<Double>? {
        guard let segment = project.plan?.segments.first(where: { $0.id == segmentID }),
              let take = segment.takes.first(where: { $0.id == highlight.takeId }),
              let clips = take.clips, !clips.isEmpty,
              let map = try? StudioTimelineMap(timeline: StudioTimeline(clips: clips), sources: project.mediaSources ?? []) else {
            return nil
        }
        return StudioHighlightAnchors.range(start: highlight.start, end: highlight.end, in: map)
    }

    /// The range Fix proposes for a project highlight that needs review: the end that still
    /// resolves is kept and the other goes to the end or start of that end's clip.
    static func fixedProjectRange(_ highlight: StudioProjectHighlight, in map: StudioTimelineMap) -> Range<Double>? {
        let start = StudioHighlightAnchors.resolve(highlight.start, in: map, isStart: true)
        let end = StudioHighlightAnchors.resolve(highlight.end, in: map, isStart: false)
        switch (start, end) {
        case let (start?, end?):
            if end > start { return start..<end }
            guard let clip = map.clips.first(where: { $0.id == highlight.start.clipId }), clip.projectEnd > start else { return nil }
            return start..<min(clip.projectEnd, start + defaultMaximumLength)
        case let (start?, nil):
            guard let clip = map.clips.first(where: { $0.id == highlight.start.clipId }), clip.projectEnd > start else { return nil }
            return start..<min(clip.projectEnd, start + defaultMaximumLength)
        case let (nil, end?):
            guard let clip = map.clips.first(where: { $0.id == highlight.end.clipId }), end > clip.projectStart else { return nil }
            return max(clip.projectStart, end - defaultMaximumLength)..<end
        case (nil, nil):
            return nil
        }
    }
}

/// A highlight as the Highlights lane draws it on the selected clip, in that clip's source time.
struct StudioHighlightBand: Equatable, Identifiable {
    var item: StudioHighlightItem
    var sourceStart: Double
    var sourceEnd: Double
    /// Whether the highlight goes on into the clip before or after this one.
    var continuesBefore: Bool
    var continuesAfter: Bool

    var id: StudioHighlightKey { item.key }
}

/// What the Highlights lane, the highlight bar and the menus say.
enum StudioHighlightText {
    static let needsReviewMessage = "This highlight needs review. Choose Fix, or drag its In and Out, before using it."
    static let tooLongForGif = "A GIF can be up to 30 seconds. Shorten this highlight to make a GIF."
    static let emptyMessage = "Set the highlight’s Out after its In."
    static let emptyLane = "No highlights yet. Drag across here or press ⇧I"

    static func upgradeMessage(_ project: StudioProject) -> String? {
        guard project.schemaVersion < StudioProjectHighlight.minimumSchemaVersion else { return nil }
        var message = "Adding a highlight upgrades this project to version 4. Older versions of Tiny Clips won’t open it."
        if project.schemaVersion == 1 {
            message += " This recording becomes a one-clip timeline."
            if project.sources.screen.external {
                message += " Studio will copy the original video into the project. The original stays where it is."
            }
        }
        return message
    }

    /// "Highlight A, Open the picker, 2.4 seconds", or "…, needs review".
    static func accessibilityLabel(_ item: StudioHighlightItem) -> String {
        let kind = item.isStep ? "Step \(item.tag) highlight" : "Highlight \(item.tag)"
        let detail = item.needsReview ? "needs review" : StudioEditorModel.secondsText(item.duration)
        return "\(kind), \(item.name), \(detail)"
    }

    static func lengthText(_ seconds: Double) -> String {
        String(format: "%.1f s", max(0, seconds))
    }
}

// MARK: - Snapping

/// Where a dragged highlight edge lands: on the nearest of `targets` within `threshold` points,
/// or where the pointer has it. Holding Option drags without snapping.
enum StudioHighlightSnap {
    static let threshold = 6.0

    static func snap(_ time: Double, to targets: [Double], pointsPerSecond: Double, threshold: Double = threshold) -> Double {
        guard time.isFinite, pointsPerSecond.isFinite, pointsPerSecond > 0 else { return time }
        let reach = threshold / pointsPerSecond
        var best: Double?
        var bestDistance = Double.infinity
        for target in targets where target.isFinite {
            let distance = abs(target - time)
            if distance <= reach, distance < bestDistance {
                best = target
                bestDistance = distance
            }
        }
        return best ?? time
    }
}

// MARK: - Editing

extension StudioEditorModel {
    /// Where a highlight goes when one part of it is dragged to finished time `time`. It stays
    /// inside `bounds` (the video, or a step highlight's step) and at least one frame long. A new
    /// highlight dragged across the lane uses `.end` from where the press began, and turns
    /// around when dragged back past it.
    static func highlightTiming(
        start: Double, end: Double, part: StudioLaneBlockPart, time: Double,
        bounds: Range<Double>, frame: Double
    ) -> StudioTimeRange? {
        guard start.isFinite, end.isFinite, time.isFinite, bounds.upperBound > bounds.lowerBound else { return nil }
        let minimum = min(max(frame, 1e-6), bounds.upperBound - bounds.lowerBound)
        if part == .end, time < start {
            let lower = max(bounds.lowerBound, min(time, start - minimum))
            let upper = min(bounds.upperBound, max(start, lower + minimum))
            return upper > lower ? StudioTimeRange(start: lower, end: upper) : nil
        }
        return rangeTiming(start: start, end: end, earliest: bounds.lowerBound, latestEnd: bounds.upperBound,
                           minimum: minimum, part: part, time: time)
    }

    var highlightItems: [StudioHighlightItem] { StudioHighlights.items(in: manifest) }

    /// Adds or moves the project highlight `id` to finished-time `range`, as one undo step. The
    /// first highlight of a project below version 4 makes it version 4 in the same step. False
    /// when nothing changed or the range is not on the timeline.
    @discardableResult
    mutating func setProjectHighlight(id: String, name: String, range: Range<Double>) -> Bool {
        guard let map = (try? StudioTimelineMap(project: manifest)) ?? nil else { return false }
        let existing = manifest.highlights.first { $0.id == id }
        guard let highlight = StudioHighlights.makeProjectHighlight(id: id, name: name, range: range, in: map, existing: existing) else {
            return false
        }
        var list = manifest.highlights
        if let index = list.firstIndex(where: { $0.id == id }) {
            list[index] = highlight
        } else {
            list.append(highlight)
        }
        return setProjectHighlights(list)
    }

    /// Renames a project highlight without moving it, as one undo step.
    @discardableResult
    mutating func renameProjectHighlight(id: String, to name: String) -> Bool {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, let index = manifest.highlights.firstIndex(where: { $0.id == id }) else { return false }
        var list = manifest.highlights
        list[index].name = trimmed
        return setProjectHighlights(list)
    }

    /// Takes a project highlight out, as one undo step.
    @discardableResult
    mutating func removeProjectHighlight(id: String) -> Bool {
        guard manifest.highlights.contains(where: { $0.id == id }) else { return false }
        return setProjectHighlights(manifest.highlights.filter { $0.id != id })
    }

    /// A copy of a project highlight right after it, with the next free name. The new ID, or nil.
    @discardableResult
    mutating func duplicateProjectHighlight(id: String, newID: String = UUID().uuidString) -> String? {
        guard let index = manifest.highlights.firstIndex(where: { $0.id == id }),
              !manifest.highlights.contains(where: { $0.id == newID }) else { return nil }
        var copy = manifest.highlights[index]
        copy.id = newID
        copy.name = StudioHighlights.nextName(existing: StudioHighlights.names(in: manifest))
        var list = manifest.highlights
        list.insert(copy, at: index + 1)
        return setProjectHighlights(list) ? newID : nil
    }

    private mutating func setProjectHighlights(_ list: [StudioProjectHighlight]) -> Bool {
        let upgrade = !list.isEmpty && manifest.schemaVersion < StudioProjectHighlight.minimumSchemaVersion
        guard list != manifest.highlights || upgrade else { return false }
        mutate({ _ in }, manifest: {
            $0.highlights = list
            if upgrade { $0.schemaVersion = StudioProjectHighlight.minimumSchemaVersion }
        })
        return true
    }
}
