import Foundation

/// Repairs a planned project so its timeline and plan agree (studio-project-format.md section 17.4).
/// The result depends only on the input, so both platforms produce the same project, and reconciling a
/// reconciled project changes nothing.
enum StudioPlanReconciler {
    private final class SegmentState {
        let segment: StudioPlanSegment
        var takes: [StudioPlanTake]
        var status: StudioSegmentStatus
        var activeTakeId: String?
        var hasRun = false

        init(_ segment: StudioPlanSegment) {
            self.segment = segment
            takes = segment.takes
            status = segment.status
            activeTakeId = segment.activeTakeId
        }
    }

    static func reconcile(_ project: StudioProject) -> StudioProject {
        guard let plan = project.plan else { return project }
        let mediaSources = project.mediaSources ?? []
        var clips = project.timeline?.clips ?? []
        let original = plan.segments

        var usedIDs = Set<String>()
        var takesByID: [String: StudioPlanTake] = [:]
        var states: [String: SegmentState] = [:]
        for segment in original {
            usedIDs.insert(segment.id)
            for take in segment.takes {
                usedIDs.insert(take.id)
                if takesByID[take.id] == nil { takesByID[take.id] = take }
            }
            if states[segment.id] == nil { states[segment.id] = SegmentState(segment) }
        }

        func unique(_ id: String) -> String {
            var candidate = id
            var suffix = 2
            while !usedIDs.insert(candidate).inserted {
                candidate = "\(id)-\(suffix)"
                suffix += 1
            }
            return candidate
        }

        func chooseTake(_ state: SegmentState, _ runClips: ArraySlice<StudioTimelineClip>) -> String {
            for clip in runClips {
                if let tagged = clip.takeId, !tagged.isEmpty, state.takes.contains(where: { $0.id == tagged }) {
                    return tagged
                }
            }
            let recreated = runClips.lazy.compactMap(\.takeId).first { !$0.isEmpty && !usedIDs.contains($0) }
            let takeID = recreated ?? unique("take-" + runClips[runClips.startIndex].id)
            usedIDs.insert(takeID)
            let take = StudioPlanTake(
                id: takeID,
                name: "Take \(nextTakeNumber(state.takes))",
                createdAt: project.modifiedAt,
                origin: .imported,
                sourceIds: distinctSources(runClips)
            )
            state.takes.append(take)
            if takesByID[takeID] == nil { takesByID[takeID] = take }
            return takeID
        }

        // A run tagged with an ID that is already a take's gets a new segment; later runs of that tag follow it.
        var aliases: [String: String] = [:]
        var runSegmentIDs: [String] = []
        for run in runs(clips) {
            let first = clips[run.start]
            let runClips = clips[run.start..<(run.start + run.length)]
            let key = aliases[run.segmentID] ?? run.segmentID
            let state: SegmentState
            let takeID: String
            if key.isEmpty || states[key] == nil {
                let segmentID = !key.isEmpty && !usedIDs.contains(key) ? key : unique("segment-" + first.id)
                usedIDs.insert(segmentID)
                if !key.isEmpty && segmentID != key {
                    aliases[key] = segmentID
                }
                state = SegmentState(StudioPlanSegment(id: segmentID, title: first.name, status: .recorded))
                states[segmentID] = state
                takeID = chooseTake(state, runClips)
            } else if let existing = states[key], existing.hasRun {
                let from = existing.segment
                let segmentID = unique("segment-" + first.id)
                state = SegmentState(StudioPlanSegment(
                    id: segmentID,
                    title: from.title,
                    notes: from.notes,
                    script: from.script,
                    status: .recorded,
                    capture: from.capture,
                    recording: from.recording,
                    layout: from.layout
                ))
                states[segmentID] = state
                takeID = unique("take-" + first.id)
                let origin: StudioTakeOrigin
                if let tagged = first.takeId, let take = takesByID[tagged] {
                    origin = take.origin
                } else {
                    origin = .imported
                }
                let take = StudioPlanTake(
                    id: takeID,
                    name: "Take 1",
                    createdAt: project.modifiedAt,
                    origin: origin,
                    sourceIds: distinctSources(runClips)
                )
                state.takes.append(take)
                if takesByID[takeID] == nil { takesByID[takeID] = take }
            } else {
                state = states[key]!
                takeID = chooseTake(state, runClips)
            }

            state.hasRun = true
            state.status = .recorded
            state.activeTakeId = takeID
            runSegmentIDs.append(state.segment.id)
            for index in run.start..<(run.start + run.length) {
                if clips[index].segmentId != state.segment.id || clips[index].takeId != takeID {
                    clips[index].segmentId = state.segment.id
                    clips[index].takeId = takeID
                }
            }
        }

        var durations: [String: Double] = [:]
        for source in mediaSources where durations[source.id] == nil {
            durations[source.id] = source.sources.screen.duration
        }

        func isUsable(_ clip: StudioTimelineClip) -> Bool {
            guard let duration = durations[clip.sourceId] else { return false }
            return clip.sourceStart.isFinite && clip.sourceEnd.isFinite
                && clip.sourceStart >= 0 && clip.sourceEnd > clip.sourceStart && clip.sourceEnd <= duration
        }

        func finish(_ state: SegmentState) -> StudioPlanSegment {
            let takes = state.takes.map { take -> StudioPlanTake in
                var stash: [StudioTimelineClip]?
                if !(state.hasRun && take.id == state.activeTakeId), let clips = take.clips, !clips.isEmpty {
                    let usable = clips.filter(isUsable).map { clip -> StudioTimelineClip in
                        var tagged = clip
                        tagged.segmentId = state.segment.id
                        tagged.takeId = take.id
                        return tagged
                    }
                    stash = usable.isEmpty ? nil : usable
                }
                var result = take
                result.clips = stash
                return result
            }

            var status = state.status
            var activeTakeID = state.activeTakeId
            if !state.hasRun {
                if status == .recorded || status == .notRecorded {
                    status = .notRecorded
                    activeTakeID = nil
                } else if let active = activeTakeID, !takes.contains(where: { $0.id == active }) {
                    activeTakeID = nil
                }
            }

            var segment = state.segment
            segment.status = status
            segment.activeTakeId = activeTakeID
            segment.takes = takes
            return segment
        }

        // Segments with runs follow the timeline; the others stay after the run they followed.
        let withRun = Set(runSegmentIDs)
        var unanchored: [String] = []
        var anchored: [String: [String]] = [:]
        var anchor: String?
        for segment in original {
            if withRun.contains(segment.id) {
                anchor = segment.id
            } else if let anchor {
                anchored[anchor, default: []].append(segment.id)
            } else {
                unanchored.append(segment.id)
            }
        }

        var order = unanchored
        for segmentID in runSegmentIDs {
            order.append(segmentID)
            order.append(contentsOf: anchored[segmentID] ?? [])
        }

        var result = project
        result.mediaSources = mediaSources
        var timeline = project.timeline ?? StudioTimeline()
        timeline.clips = clips
        result.timeline = timeline
        var reconciledPlan = plan
        reconciledPlan.segments = order.compactMap { states[$0].map(finish) }
        result.plan = reconciledPlan
        return result
    }

    private static func runs(_ clips: [StudioTimelineClip]) -> [(segmentID: String, start: Int, length: Int)] {
        var result: [(segmentID: String, start: Int, length: Int)] = []
        var start = 0
        var index = 1
        while index <= clips.count {
            if index == clips.count || (clips[index].segmentId ?? "") != (clips[start].segmentId ?? "") {
                if index > start {
                    result.append((clips[start].segmentId ?? "", start, index - start))
                }
                start = index
            }
            index += 1
        }
        return result
    }

    static func distinctSources<C: Collection>(_ clips: C) -> [String] where C.Element == StudioTimelineClip {
        var seen = Set<String>()
        return clips.compactMap { clip in
            !clip.sourceId.isEmpty && seen.insert(clip.sourceId).inserted ? clip.sourceId : nil
        }
    }

    /// One more than the highest N among takes named "Take N", or 1.
    static func nextTakeNumber(_ takes: [StudioPlanTake]) -> Int64 {
        var highest: Int64 = 0
        for take in takes {
            if let number = takeNumber(take.name) {
                highest = max(highest, number)
            }
        }
        return highest == Int64.max ? highest : highest + 1
    }

    private static func takeNumber(_ name: String) -> Int64? {
        let scalars = Array(name.unicodeScalars)
        let prefix = Array("Take ".unicodeScalars)
        guard scalars.count > prefix.count, Array(scalars[0..<prefix.count]) == prefix else { return nil }
        var digits = scalars[prefix.count...]
        if digits.last == "\n" { digits = digits.dropLast() }
        guard !digits.isEmpty, digits.allSatisfy({ $0.value >= 48 && $0.value <= 57 }) else { return nil }
        var text = String.UnicodeScalarView()
        text.append(contentsOf: digits)
        return Int64(String(text))
    }
}
