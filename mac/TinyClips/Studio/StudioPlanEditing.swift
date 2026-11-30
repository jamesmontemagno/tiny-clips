import Foundation

/// Whether a segment belongs in the video, is set aside for now, or is left out of this cut.
enum StudioSegmentInclusion: Sendable {
    case include
    case skip
    case exclude
}

/// The editable planning fields of a segment.
struct StudioSegmentDetails: Equatable, Sendable {
    var title: String
    var notes: String?
    var script: String?
    var capture: StudioPlanCapture?
    var recording: StudioPlanRecording?
    var layout: StudioLayout?

    init(
        title: String = "",
        notes: String? = nil,
        script: String? = nil,
        capture: StudioPlanCapture? = nil,
        recording: StudioPlanRecording? = nil,
        layout: StudioLayout? = nil
    ) {
        self.title = title
        self.notes = notes
        self.script = script
        self.capture = capture
        self.recording = recording
        self.layout = layout
    }

    init(_ segment: StudioPlanSegment) {
        self.init(
            title: segment.title, notes: segment.notes, script: segment.script,
            capture: segment.capture, recording: segment.recording, layout: segment.layout
        )
    }

    init(_ segment: StudioPlanTemplateSegment) {
        self.init(
            title: segment.title, notes: segment.notes, script: segment.script,
            capture: segment.capture, recording: segment.recording, layout: segment.layout
        )
    }
}

/// Plan operations on a v2 project. Each returns a reconciled project and leaves media files alone;
/// only `deleteTake` drops media sources, which the caller then deletes from disk.
/// Invalid requests throw `StudioProjectError.invalidProject` with a message for the user.
enum StudioPlanEditing {
    static func newSegmentID() -> String { "segment-" + UUID().uuidString.lowercased() }

    static func newTakeID() -> String { "take-" + UUID().uuidString.lowercased() }

    static func displayTitle(_ segment: StudioPlanSegment) -> String { segment.displayTitle }

    /// Turns an unplanned timeline into a plan: each run of clips from one source becomes a recorded segment.
    static func createPlan(_ project: StudioProject) throws -> StudioProject {
        guard project.schemaVersion >= 2, project.mediaSources != nil, var timeline = project.timeline else {
            throw invalid("Convert this recording to a timeline project before planning it.")
        }
        guard project.plan == nil else { throw invalid("This project already has a plan.") }

        let sources = sourcesByID(project)
        var clips = timeline.clips
        var segments: [StudioPlanSegment] = []
        var start = 0
        while start < clips.count {
            let first = clips[start]
            var end = start + 1
            while end < clips.count, clips[end].sourceId == first.sourceId { end += 1 }
            let segmentID = "segment-" + first.id
            let takeID = "take-" + first.id
            for index in start..<end {
                clips[index].segmentId = segmentID
                clips[index].takeId = takeID
            }
            segments.append(StudioPlanSegment(
                id: segmentID,
                title: StudioPlanTemplate.shorten(first.name, StudioPlanTemplate.maxTitleLength),
                status: .recorded,
                takes: [StudioPlanTake(
                    id: takeID,
                    name: "Take 1",
                    createdAt: project.modifiedAt,
                    origin: originOf(sources[first.sourceId]),
                    sourceIds: [first.sourceId]
                )],
                activeTakeId: takeID
            ))
            start = end
        }

        var result = project
        result.plan = StudioPlan(segments: segments)
        timeline.clips = clips
        result.timeline = timeline
        return StudioPlanReconciler.reconcile(result)
    }

    static func addSegment(
        _ project: StudioProject,
        details: StudioSegmentDetails,
        at index: Int? = nil
    ) throws -> (project: StudioProject, segmentID: String) {
        let result = try addSegments(project, details: [details], at: index)
        return (result.project, result.segmentIDs[0])
    }

    /// Adds segments still to record at a plan position, or at the end.
    static func addSegments(
        _ project: StudioProject,
        details: [StudioSegmentDetails],
        at index: Int? = nil
    ) throws -> (project: StudioProject, segmentIDs: [String]) {
        let plan = try requirePlan(project)
        let added = try details.map { item -> StudioPlanSegment in
            let normalized = try normalize(item, previous: nil)
            return StudioPlanSegment(
                id: newSegmentID(),
                title: normalized.title,
                notes: normalized.notes,
                script: normalized.script,
                status: .notRecorded,
                capture: normalized.capture,
                recording: normalized.recording,
                layout: normalized.layout
            )
        }
        return try insertSegments(project, plan: plan, added: added, at: index)
    }

    static func applyTemplate(
        _ project: StudioProject,
        template: StudioPlanTemplate,
        at index: Int? = nil
    ) throws -> (project: StudioProject, segmentIDs: [String]) {
        let plan = try requirePlan(project)
        return try insertSegments(project, plan: plan, added: template.createSegments(newID: newSegmentID), at: index)
    }

    /// Changes a segment's planning fields. Its takes, status and timeline clips stay as they are.
    static func updateSegment(_ project: StudioProject, segmentID: String, details: StudioSegmentDetails) throws -> StudioProject {
        let plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        let previous = plan.segments[index]
        let normalized = try normalize(details, previous: previous)
        var updated = previous
        updated.title = normalized.title
        updated.notes = normalized.notes
        updated.script = normalized.script
        updated.capture = normalized.capture
        updated.recording = normalized.recording
        updated.layout = normalized.layout
        return updated == previous ? project : StudioPlanReconciler.reconcile(withSegment(project, index, updated))
    }

    /// Moves a segment in the plan and its clips with it, keeping the timeline in plan order.
    static func moveSegment(_ project: StudioProject, segmentID: String, to index: Int) throws -> StudioProject {
        let plan = try requirePlan(project)
        let from = try indexOf(plan, segmentID)
        let to = min(max(0, index), plan.segments.count - 1)
        guard from != to else { return project }

        var segments = plan.segments
        let moving = segments.remove(at: from)
        segments.insert(moving, at: to)
        var timeline = timelineOf(project)
        let known = Set(segments.map(\.id))
        var clips: [StudioTimelineClip] = []
        for segment in segments {
            clips.append(contentsOf: timeline.clips.filter { $0.segmentId == segment.id })
        }
        clips.append(contentsOf: timeline.clips.filter { $0.segmentId.map { !known.contains($0) } ?? true })
        var result = project
        var reordered = plan
        reordered.segments = segments
        result.plan = reordered
        timeline.clips = firstCut(clips)
        result.timeline = timeline
        return StudioPlanReconciler.reconcile(result)
    }

    /// Removes a segment and its clips. Its media stays in the project, so the removal can be undone.
    static func removeSegment(_ project: StudioProject, segmentID: String) throws -> StudioProject {
        var plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        var timeline = timelineOf(project)
        plan.segments.remove(at: index)
        timeline.clips = firstCut(timeline.clips.filter { $0.segmentId != segmentID })
        var result = project
        result.plan = plan
        result.timeline = timeline
        return StudioPlanReconciler.reconcile(result)
    }

    /// Skipping or excluding a segment takes its clips off the timeline and keeps them with the take;
    /// including it again puts that take back where the segment belongs.
    static func setSegmentInclusion(
        _ project: StudioProject,
        segmentID: String,
        inclusion: StudioSegmentInclusion
    ) throws -> StudioProject {
        let plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        let segment = plan.segments[index]
        switch inclusion {
        case .skip, .exclude:
            let status: StudioSegmentStatus = inclusion == .skip ? .skipped : .excluded
            guard segment.status != status else { return project }
            let parked = takeOffTimeline(project, index)
            var updated = parked.plan!.segments[index]
            updated.status = status
            return StudioPlanReconciler.reconcile(withSegment(parked, index, updated))
        case .include:
            guard segment.status == .skipped || segment.status == .excluded else { return project }
            let take = segment.activeTake ?? newest(segment.takes)
            if let take, let restored = try restore(project, index, takeID: take.id) {
                return StudioPlanReconciler.reconcile(restored)
            }
            var updated = segment
            updated.status = .notRecorded
            updated.activeTakeId = nil
            return StudioPlanReconciler.reconcile(withSegment(project, index, updated))
        }
    }

    /// Makes a take the segment's active take, swapping it onto the timeline when the segment is recorded.
    static func selectTake(_ project: StudioProject, segmentID: String, takeID: String) throws -> StudioProject {
        let plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        let segment = plan.segments[index]
        _ = try requireTake(segment, takeID)
        let onTimeline = timelineOf(project).clips.contains { $0.segmentId == segmentID }
        if segment.status == .skipped || segment.status == .excluded {
            guard segment.activeTakeId != takeID else { return project }
            var updated = segment
            updated.activeTakeId = takeID
            return StudioPlanReconciler.reconcile(withSegment(project, index, updated))
        }
        if onTimeline && segment.activeTakeId == takeID { return project }
        guard let restored = try restore(takeOffTimeline(project, index), index, takeID: takeID) else {
            throw invalid("This take's recordings are no longer in the project.")
        }
        return StudioPlanReconciler.reconcile(restored)
    }

    /// Deletes a take and drops the media sources nothing else uses. The next newest take replaces it on the
    /// timeline. The caller deletes the removed sources' files, so this cannot be undone.
    static func deleteTake(
        _ project: StudioProject,
        segmentID: String,
        takeID: String
    ) throws -> (project: StudioProject, removedSourceIDs: [String]) {
        let plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        let segment = plan.segments[index]
        let take = try requireTake(segment, takeID)
        let timeline = timelineOf(project)
        let run = timeline.clips.filter { $0.segmentId == segmentID }
        let onTimeline = !run.isEmpty && (run.contains { $0.takeId == takeID } || segment.activeTakeId == takeID)
        let takes = segment.takes.filter { $0.id != takeID }
        let next = newest(takes)

        var result = project
        if onTimeline {
            var trimmed = timeline
            trimmed.clips = firstCut(timeline.clips.filter { $0.segmentId != segmentID })
            result.timeline = trimmed
        }
        var updated = segment
        updated.takes = takes
        updated.status = onTimeline ? .notRecorded : segment.status
        updated.activeTakeId = segment.activeTakeId == takeID ? next?.id : segment.activeTakeId
        result = withSegment(result, index, updated)
        if onTimeline, let next {
            result = try restore(result, index, takeID: next.id) ?? result
        }

        var candidates = Set(take.sourceIds)
        candidates.formUnion((take.clips ?? []).map(\.sourceId))
        if onTimeline { candidates.formUnion(run.map(\.sourceId)) }
        let referenced = referencedSources(result)
        let mediaSources = result.mediaSources ?? []
        let removed = mediaSources.filter { candidates.contains($0.id) && !referenced.contains($0.id) }
        let removedIDs = Set(removed.map(\.id))
        if !removed.isEmpty {
            let remaining = mediaSources.filter { !removedIDs.contains($0.id) }
            result.sources = reanchor(result, removed: removed, remaining: remaining)
            result.mediaSources = remaining
        }
        var ordered: [String] = []
        for source in removed where !ordered.contains(source.id) { ordered.append(source.id) }
        return (StudioPlanReconciler.reconcile(result), ordered)
    }

    /// Lands a newly recorded or imported take on a segment. `project` already holds the take's media
    /// sources; its previous take is kept with the segment.
    static func landTake(
        _ project: StudioProject,
        segmentID: String,
        clips: [StudioTimelineClip],
        origin: StudioTakeOrigin,
        createdAt: Date
    ) throws -> (project: StudioProject, takeID: String) {
        let plan = try requirePlan(project)
        let index = try indexOf(plan, segmentID)
        guard !clips.isEmpty else { throw invalid("The take has nothing to add to the timeline.") }
        let sources = sourcesByID(project)
        guard clips.allSatisfy({ sources[$0.sourceId] != nil }) else {
            throw invalid("The take's recording is not in the project.")
        }
        let parked = takeOffTimeline(project, index)
        var segment = parked.plan!.segments[index]
        let id = newTakeID()
        let name = segment.displayTitle
        let run = clips.map { clip -> StudioTimelineClip in
            var landed = withLayout(clip, segment.layout, sources)
            landed.name = name
            landed.segmentId = segmentID
            landed.takeId = id
            return landed
        }
        let take = StudioPlanTake(
            id: id,
            name: "Take \(StudioPlanReconciler.nextTakeNumber(segment.takes))",
            createdAt: createdAt,
            origin: origin,
            sourceIds: StudioPlanReconciler.distinctSources(run)
        )
        var timeline = timelineOf(parked)
        var remaining = timeline.clips
        remaining.insert(contentsOf: run, at: slot(remaining, parked.plan!, index))
        timeline.clips = firstCut(remaining)
        var result = parked
        result.timeline = timeline
        segment.status = .recorded
        segment.takes.append(take)
        segment.activeTakeId = id
        return (StudioPlanReconciler.reconcile(withSegment(result, index, segment)), id)
    }

    /// Places imported clips on a planned timeline. Each becomes a recorded segment of its own, inserted at a
    /// run boundary so no segment is split.
    static func placeImports(
        _ project: StudioProject,
        imported: [StudioTimelineClip],
        at index: Int,
        createdAt: Date
    ) throws -> StudioProject {
        var plan = try requirePlan(project)
        var timeline = timelineOf(project)
        let sources = sourcesByID(project)
        let at = snapInsertionIndex(timeline.clips, index)
        var planAt = plan.segments.count
        if at < timeline.clips.count, let nextID = timeline.clips[at].segmentId,
           let found = plan.segments.firstIndex(where: { $0.id == nextID }) {
            planAt = found
        }

        var segments: [StudioPlanSegment] = []
        var run: [StudioTimelineClip] = []
        for clip in imported {
            let segmentID = newSegmentID()
            let takeID = newTakeID()
            segments.append(StudioPlanSegment(
                id: segmentID,
                title: StudioPlanTemplate.shorten(clip.name, StudioPlanTemplate.maxTitleLength),
                status: .recorded,
                takes: [StudioPlanTake(
                    id: takeID,
                    name: "Take 1",
                    createdAt: createdAt,
                    origin: originOf(sources[clip.sourceId]),
                    sourceIds: [clip.sourceId]
                )],
                activeTakeId: takeID
            ))
            var tagged = clip
            tagged.segmentId = segmentID
            tagged.takeId = takeID
            run.append(tagged)
        }

        var clips = timeline.clips
        clips.insert(contentsOf: run, at: at)
        plan.segments.insert(contentsOf: segments, at: planAt)
        timeline.clips = firstCut(clips)
        var result = project
        result.plan = plan
        result.timeline = timeline
        return StudioPlanReconciler.reconcile(result)
    }

    /// Moves an index that falls inside a segment's run to the end of that run.
    static func snapInsertionIndex(_ clips: [StudioTimelineClip], _ index: Int) -> Int {
        var at = min(max(0, index), clips.count)
        while at > 0, at < clips.count, let segmentID = clips[at - 1].segmentId, clips[at].segmentId == segmentID {
            at += 1
        }
        return at
    }

    /// The run boundary nearest a project time.
    static func insertionIndex(atProjectTime projectTime: Double, in project: StudioProject) throws -> Int {
        let timeline = timelineOf(project)
        guard !timeline.clips.isEmpty, projectTime.isFinite else { return timeline.clips.count }
        let map = try StudioTimelineMap(timeline: timeline, sources: project.mediaSources ?? [])
        var index = 0
        for (offset, clip) in map.clips.enumerated() where projectTime >= (clip.projectStart + clip.projectEnd) / 2 {
            index = offset + 1
        }
        let snapped = snapInsertionIndex(timeline.clips, index)
        var runStart = index
        while runStart > 0, runStart < timeline.clips.count, let segmentID = timeline.clips[runStart - 1].segmentId,
              timeline.clips[runStart].segmentId == segmentID {
            runStart -= 1
        }

        // Inside a run, choose whichever of its two boundaries is closer.
        if snapped != index && runStart != index {
            let start = map.clips[runStart].projectStart
            let end = map.clips[snapped - 1].projectEnd
            return projectTime - start < end - projectTime ? runStart : snapped
        }
        return snapped
    }

    static func firstRunClipID(_ project: StudioProject, segmentID: String) -> String? {
        project.timeline?.clips.first { $0.segmentId == segmentID }?.id
    }

    /// The first and last timeline index of a segment's run, or nil when it has no clips.
    static func runRange(_ timeline: StudioTimeline, segmentID: String) -> ClosedRange<Int>? {
        guard let start = timeline.clips.firstIndex(where: { $0.segmentId == segmentID }) else { return nil }
        var end = start
        while end + 1 < timeline.clips.count, timeline.clips[end + 1].segmentId == segmentID { end += 1 }
        return start...end
    }

    static func normalize(_ details: StudioSegmentDetails, previous: StudioPlanSegment?) throws -> StudioSegmentDetails {
        // Only changed fields are checked, so a project with longer text from elsewhere stays editable.
        let title = details.title
        if title != previous?.title && StudioPlanTemplate.length(title) > StudioPlanTemplate.maxTitleLength {
            throw invalid("A segment title can be at most \(StudioPlanTemplate.maxTitleLength) characters.")
        }
        var capture = details.capture
        if capture != previous?.capture { capture = try normalizeCapture(capture) }
        var recording = details.recording
        if recording != previous?.recording { recording = try normalizeRecording(recording) }
        return StudioSegmentDetails(
            title: title,
            notes: try text(details.notes, previous: previous?.notes, maximum: StudioPlanTemplate.maxNotesLength, label: "Notes"),
            script: try text(details.script, previous: previous?.script, maximum: StudioPlanTemplate.maxScriptLength, label: "A script"),
            capture: capture,
            recording: recording,
            layout: details.layout
        )
    }

    // MARK: - Helpers

    private static func insertSegments(
        _ project: StudioProject,
        plan: StudioPlan,
        added: [StudioPlanSegment],
        at index: Int?
    ) throws -> (project: StudioProject, segmentIDs: [String]) {
        guard !added.isEmpty else { throw invalid("Add at least one segment.") }
        guard plan.segments.count + added.count <= StudioPlanTemplate.maxSegments else {
            throw invalid("A plan can have at most \(StudioPlanTemplate.maxSegments) segments.")
        }
        let at = min(max(0, index ?? plan.segments.count), plan.segments.count)
        var updated = plan
        updated.segments.insert(contentsOf: added, at: at)
        var result = project
        result.plan = updated
        return (StudioPlanReconciler.reconcile(result), added.map(\.id))
    }

    /// Takes a segment's clips off the timeline and keeps them with the take they came from.
    private static func takeOffTimeline(_ project: StudioProject, _ index: Int) -> StudioProject {
        var segment = project.plan!.segments[index]
        var timeline = timelineOf(project)
        let run = timeline.clips.filter { $0.segmentId == segment.id }
        guard !run.isEmpty else { return project }
        let takeID: String?
        if let tagged = run[0].takeId, segment.takes.contains(where: { $0.id == tagged }) {
            takeID = tagged
        } else {
            takeID = segment.activeTakeId
        }
        timeline.clips = firstCut(timeline.clips.filter { $0.segmentId != segment.id })
        var result = project
        result.timeline = timeline
        segment.takes = segment.takes.map { take in
            guard take.id == takeID else { return take }
            var parked = take
            parked.clips = run
            return parked
        }
        segment.activeTakeId = takeID
        return withSegment(result, index, segment)
    }

    /// Puts a take on the timeline in its segment's slot, or returns nil when none of its media remains.
    private static func restore(_ project: StudioProject, _ index: Int, takeID: String) throws -> StudioProject? {
        var segment = project.plan!.segments[index]
        let take = try requireTake(segment, takeID)
        var timeline = timelineOf(project)
        var remaining = timeline.clips.filter { $0.segmentId != segment.id }
        let sources = sourcesByID(project)
        var used = Set(sources.keys).union(remaining.map(\.id))
        var run: [StudioTimelineClip] = []
        for clip in take.clips ?? [] where isUsable(clip, sources) {
            var restored = clip
            if restored.id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || !used.insert(restored.id).inserted {
                restored.id = UUID().uuidString.lowercased()
                used.insert(restored.id)
            }
            restored.segmentId = segment.id
            restored.takeId = take.id
            run.append(restored)
        }
        if run.isEmpty {
            guard let source = take.sourceIds.lazy.compactMap({ sources[$0] }).first(where: {
                $0.sources.screen.duration.isFinite && $0.sources.screen.duration > 0
            }) else { return nil }
            run.append(freshClip(project, segment, takeID: take.id, source: source))
        }

        remaining.insert(contentsOf: run, at: slot(remaining, project.plan!, index))
        timeline.clips = firstCut(remaining)
        var result = project
        result.timeline = timeline
        segment.status = .recorded
        segment.activeTakeId = take.id
        segment.takes = segment.takes.map { item in
            guard item.id == take.id else { return item }
            var placed = item
            placed.clips = nil
            return placed
        }
        return withSegment(result, index, segment)
    }

    /// Where a segment's clips go: after the nearest earlier segment that has clips, or first.
    private static func slot(_ clips: [StudioTimelineClip], _ plan: StudioPlan, _ index: Int) -> Int {
        var segmentIndex = index - 1
        while segmentIndex >= 0 {
            let segmentID = plan.segments[segmentIndex].id
            if let last = clips.lastIndex(where: { $0.segmentId == segmentID }) { return last + 1 }
            segmentIndex -= 1
        }
        return 0
    }

    private static func freshClip(
        _ project: StudioProject,
        _ segment: StudioPlanSegment,
        takeID: String,
        source: StudioMediaSource
    ) -> StudioTimelineClip {
        var screen = project.screen
        screen.crop = nil
        return StudioTimelineClip(
            id: UUID().uuidString.lowercased(),
            sourceId: source.id,
            name: segment.displayTitle,
            sourceStart: 0,
            sourceEnd: source.sources.screen.duration,
            screen: screen,
            camera: StudioCameraStyle(),
            scenes: [StudioScene(layout: source.sources.camera == nil ? .screen : segment.layout ?? .bubble)],
            zooms: [],
            audio: StudioAudio(),
            overlays: StudioOverlays(branding: project.overlays.branding),
            captions: StudioCaptions(),
            segmentId: segment.id,
            takeId: takeID
        )
    }

    private static func withLayout(
        _ clip: StudioTimelineClip,
        _ layout: StudioLayout?,
        _ sources: [String: StudioMediaSource]
    ) -> StudioTimelineClip {
        guard let layout, let source = sources[clip.sourceId], source.sources.camera != nil,
              (clip.scenes?.count ?? 0) <= 1 else { return clip }
        var scene = clip.scenes?.first ?? StudioScene()
        scene.layout = layout
        var result = clip
        result.scenes = [scene]
        return result
    }

    /// The root sources own their files and size a legacy canvas, so move them off media that is going away.
    private static func reanchor(
        _ project: StudioProject,
        removed: [StudioMediaSource],
        remaining: [StudioMediaSource]
    ) -> StudioSources {
        let file = project.sources.screen.file
        guard removed.contains(where: { $0.sources.screen.file.caseInsensitiveCompare(file) == .orderedSame }) else {
            return project.sources
        }
        let firstClipSource = project.timeline?.clips.first?.sourceId
        return (remaining.first { $0.id == firstClipSource } ?? remaining.first)?.sources ?? StudioSources()
    }

    static func referencedSources(_ project: StudioProject) -> Set<String> {
        var referenced = Set((project.timeline?.clips ?? []).map(\.sourceId))
        for take in project.plan?.segments.flatMap(\.takes) ?? [] {
            referenced.formUnion(take.sourceIds)
            referenced.formUnion((take.clips ?? []).map(\.sourceId))
        }
        return referenced
    }

    private static func isUsable(_ clip: StudioTimelineClip, _ sources: [String: StudioMediaSource]) -> Bool {
        guard let source = sources[clip.sourceId] else { return false }
        return clip.sourceStart.isFinite && clip.sourceEnd.isFinite
            && clip.sourceStart >= 0 && clip.sourceEnd > clip.sourceStart
            && clip.sourceEnd <= source.sources.screen.duration
    }

    static func originOf(_ source: StudioMediaSource?) -> StudioTakeOrigin {
        guard let source else { return .imported }
        return source.kind == .nativeRecording || source.extra[StudioMediaSource.takeProjectIDKey] != nil ? .recorded : .imported
    }

    static func newest(_ takes: [StudioPlanTake]) -> StudioPlanTake? {
        var best: (take: StudioPlanTake, index: Int)?
        for (index, take) in takes.enumerated() {
            if let current = best, (current.take.createdAt, current.index) > (take.createdAt, index) { continue }
            best = (take, index)
        }
        return best?.take
    }

    private static func firstCut(_ clips: [StudioTimelineClip]) -> [StudioTimelineClip] {
        var result = clips
        if !result.isEmpty, result[0].transitionIn != .cut {
            result[0].transitionIn = .cut
        }
        return result
    }

    private static func withSegment(_ project: StudioProject, _ index: Int, _ segment: StudioPlanSegment) -> StudioProject {
        var result = project
        result.plan?.segments[index] = segment
        return result
    }

    private static func timelineOf(_ project: StudioProject) -> StudioTimeline {
        project.timeline ?? StudioTimeline()
    }

    private static func sourcesByID(_ project: StudioProject) -> [String: StudioMediaSource] {
        var sources: [String: StudioMediaSource] = [:]
        for source in project.mediaSources ?? [] where sources[source.id] == nil {
            sources[source.id] = source
        }
        return sources
    }

    private static func requirePlan(_ project: StudioProject) throws -> StudioPlan {
        guard project.schemaVersion >= 2, let plan = project.plan else {
            throw invalid("This project doesn't have a plan.")
        }
        return plan
    }

    private static func indexOf(_ plan: StudioPlan, _ segmentID: String) throws -> Int {
        guard let index = plan.segments.firstIndex(where: { $0.id == segmentID }) else {
            throw invalid("That segment is no longer in the plan.")
        }
        return index
    }

    private static func requireTake(_ segment: StudioPlanSegment, _ takeID: String) throws -> StudioPlanTake {
        guard let take = segment.takes.first(where: { $0.id == takeID }) else {
            throw invalid("That take is no longer in this segment.")
        }
        return take
    }

    private static func text(_ value: String?, previous: String?, maximum: Int, label: String) throws -> String? {
        let text = value?.isEmpty == false ? value : nil
        if let text, text != previous, StudioPlanTemplate.length(text) > maximum {
            throw invalid("\(label) can be at most \(grouped(maximum)) characters.")
        }
        return text
    }

    private static func hint(_ value: String?, label: String) throws -> String? {
        guard let value, !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        guard StudioPlanTemplate.length(value) <= StudioPlanTemplate.maxDeviceLength else {
            throw invalid("\(label) can be at most \(StudioPlanTemplate.maxDeviceLength) characters.")
        }
        return value
    }

    private static func normalizeCapture(_ capture: StudioPlanCapture?) throws -> StudioPlanCapture? {
        guard var normalized = capture else { return nil }
        if var display = normalized.display {
            display.name = try hint(display.name, label: "A display name")
            if let index = display.index, index < 0 { throw invalid("A display number can't be negative.") }
            normalized.display = display.name == nil && display.index == nil && display.extra.isEmpty ? nil : display
        }
        if var window = normalized.window {
            window.appName = try hint(window.appName, label: "An app name")
            window.titleContains = try hint(window.titleContains, label: "A window title")
            normalized.window = window.appName == nil && window.titleContains == nil && window.extra.isEmpty ? nil : window
        }
        if let region = normalized.region, !region.isValid, normalized.mode != .camera {
            throw invalid("Choose a region inside the display.")
        }
        // A camera-only segment records no display, window or region, so none is kept for it.
        if normalized.mode == .camera {
            normalized.display = nil
            normalized.window = nil
            normalized.region = nil
        }
        let isEmpty = normalized.mode == .ask && normalized.display == nil && normalized.window == nil
            && normalized.region == nil && normalized.extra.isEmpty
        return isEmpty ? nil : normalized
    }

    private static func normalizeRecording(_ recording: StudioPlanRecording?) throws -> StudioPlanRecording? {
        guard var normalized = recording else { return nil }
        normalized.microphoneDevice = try hint(normalized.microphoneDevice, label: "A microphone name")
        normalized.cameraDevice = try hint(normalized.cameraDevice, label: "A camera name")
        return normalized.isEmpty && normalized.extra.isEmpty ? nil : normalized
    }

    private static func grouped(_ value: Int) -> String {
        let digits = Array(String(value))
        var result = ""
        for (offset, digit) in digits.enumerated() {
            if offset > 0 && (digits.count - offset) % 3 == 0 { result += "," }
            result.append(digit)
        }
        return result
    }

    private static func invalid(_ message: String) -> StudioProjectError {
        .invalidProject(message)
    }
}
