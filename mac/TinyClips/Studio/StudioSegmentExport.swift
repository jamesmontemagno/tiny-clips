import Foundation

/// One planned step, ready to render on its own (studio-project-format.md section 17.7). The
/// project is temporary: never save it, and never record its export as an export of the full project.
struct StudioSegmentStep: Equatable, Sendable {
    let segmentID: String
    let title: String
    let origin: Double
    let duration: Double
    let overlappingNarration: [StudioAudioClip]
    let project: StudioProject
}

enum StudioSegmentExport {
    static let ineligibleMessage = "Only an included, recorded segment can be exported on its own."

    /// The step without narration, or nil when the segment has no included, recorded run to export.
    static func find(_ project: StudioProject, segmentID: String) -> StudioSegmentStep? {
        guard project.schemaVersion >= 2, let plan = project.plan, let timeline = project.timeline,
              !timeline.clips.isEmpty, let sources = project.mediaSources,
              !segmentID.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              let segment = plan.segments.first(where: { $0.id == segmentID }),
              segment.status == .recorded, let take = segment.activeTake else { return nil }

        let inRun: (StudioTimelineClip) -> Bool = { $0.segmentId == segment.id && $0.takeId == take.id }
        guard let first = timeline.clips.firstIndex(where: inRun),
              let last = timeline.clips.lastIndex(where: inRun),
              timeline.clips[first...last].allSatisfy(inRun),
              let full = try? StudioTimelineMap(timeline: timeline, sources: sources) else { return nil }
        let origin = full.clips[first].projectStart

        var lane = Array(timeline.clips[first...last])
        lane[0].transitionIn = .cut
        let used = Set(lane.map(\.sourceId))
        let media = sources.filter { used.contains($0.id) }.map { source -> StudioMediaSource in
            var copy = source
            copy.extra[StudioMediaSource.takeProjectIDKey] = nil
            return copy
        }
        var stepTimeline = timeline
        stepTimeline.clips = lane
        stepTimeline.audioSources = []
        stepTimeline.audioClips = []
        guard let duration = try? StudioTimelineMap(timeline: stepTimeline, sources: media).duration else { return nil }
        let end = origin + duration
        stepTimeline.finishedCaptions = slice(timeline.finishedCaptions, origin: origin, duration: duration)

        var step = project
        step.plan = nil
        step.exports = []
        step.mediaSources = media
        step.timeline = stepTimeline
        let overlapping = timeline.audioClips.filter { $0.projectStart < end && $0.projectEnd > origin }
        return StudioSegmentStep(segmentID: segment.id, title: segment.title, origin: origin, duration: duration,
                                 overlappingNarration: overlapping, project: step)
    }

    static func canExport(_ project: StudioProject, segmentID: String) -> Bool {
        find(project, segmentID: segmentID) != nil
    }

    /// The step with the chosen narration. Narration is left out unless chosen.
    static func build(_ project: StudioProject, segmentID: String, narrationIDs: Set<String>) throws -> StudioSegmentStep {
        guard let step = find(project, segmentID: segmentID) else {
            throw StudioProjectError.invalidProject(ineligibleMessage)
        }
        let voices = step.overlappingNarration.filter { narrationIDs.contains($0.id) }.map { clip -> StudioAudioClip in
            var copy = clip
            let start = max(0, clip.projectStart - step.origin)
            copy.projectStart = start
            copy.sourceStart = clip.sourceStart + max(0, step.origin - clip.projectStart)
            copy.sourceEnd = min(clip.sourceEnd, copy.sourceStart + (step.duration - start))
            return copy
        }
        let voiceSources = Set(voices.map(\.sourceId))
        var result = step.project
        result.timeline?.audioClips = voices
        result.timeline?.audioSources = (project.timeline?.audioSources ?? []).filter { voiceSources.contains($0.id) }
        return StudioSegmentStep(segmentID: step.segmentID, title: step.title, origin: step.origin, duration: step.duration,
                                 overlappingNarration: step.overlappingNarration, project: result)
    }

    /// Use the sliced finished captions for this export only, after the user listened to this
    /// step's mix. Fails when the mix is no longer the one that was reviewed.
    static func markingReviewed(_ step: StudioProject, reviewedMix: String) throws -> StudioProject {
        guard step.timeline?.finishedCaptions != nil else { return step }
        guard try StudioFinishedCaptionTrack.fingerprint(step) == reviewedMix else {
            throw StudioProjectError.invalidProject("The step or its audio changed. Review the captions for this step again.")
        }
        var result = step
        result.timeline?.finishedCaptions?.reviewedMix = reviewedMix
        return result
    }

    private static func slice(_ track: StudioFinishedCaptions?, origin: Double, duration: Double) -> StudioFinishedCaptions? {
        guard var track else { return nil }
        let end = origin + duration
        track.cues = track.cues.compactMap { cue in
            var copy = cue
            var start = max(cue.start, origin)
            var stop = min(cue.end, end)
            if !cue.words.isEmpty {
                let kept = cue.words.filter {
                    let middle = ($0.start + $0.end) / 2
                    return middle >= origin && middle < end
                }
                guard let firstWord = kept.first, let lastWord = kept.last else { return nil }
                if kept.count < cue.words.count {
                    copy.text = kept.map { $0.text.trimmingCharacters(in: .whitespacesAndNewlines) }.joined(separator: " ")
                    start = max(origin, firstWord.start)
                    stop = min(end, lastWord.end)
                }
                copy.words = kept.map { word in
                    var moved = word
                    moved.start = min(max(word.start - origin, 0), duration)
                    moved.end = min(max(word.end - origin, 0), duration)
                    return moved
                }
            }
            guard stop > start else { return nil }
            copy.start = start - origin
            copy.end = stop - origin
            return copy
        }
        return track
    }
}
