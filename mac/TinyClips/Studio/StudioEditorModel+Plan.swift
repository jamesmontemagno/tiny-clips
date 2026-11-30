import Foundation

// Edits to the plan: the segments to record, their order, which are left out and which take of each
// plays, plus the timeline rules a plan adds. Each is one undo step. Recording, importing and deleting
// a take's media go through the Studio window, which owns the project's files.
extension StudioEditorModel {
    var plan: StudioPlan? { manifest.plan }
    var isPlanned: Bool { manifest.plan != nil }

    /// A plan with nothing on its timeline: there is nothing to preview, export or draw a poster of.
    var isPlanOnly: Bool { manifest.isPlanOnly }

    func segment(id: String) -> StudioPlanSegment? {
        manifest.plan?.segments.first { $0.id == id }
    }

    /// The segment the selected clip belongs to, so the plan follows the timeline's selection.
    var selectedSegmentID: String? { isPlanned ? selectedClip?.segmentId : nil }

    /// Turns a timeline into a plan: each run of clips from one recording becomes a recorded segment.
    /// A single recording becomes a timeline project first.
    @discardableResult
    mutating func createPlan() throws -> Bool {
        try editPlan(StudioPlanEditing.createPlan(StudioTimelineEditing.timelineProject(from: manifest)),
                     selecting: selectedClip?.id)
    }

    @discardableResult
    mutating func addSegments(_ details: [StudioSegmentDetails], at index: Int? = nil) throws -> [String] {
        let (updated, ids) = try StudioPlanEditing.addSegments(manifest, details: details, at: index)
        editPlan(updated, selecting: selectedClip?.id)
        return ids
    }

    @discardableResult
    mutating func applyTemplate(_ template: StudioPlanTemplate, at index: Int? = nil) throws -> [String] {
        let (updated, ids) = try StudioPlanEditing.applyTemplate(manifest, template: template, at: index)
        editPlan(updated, selecting: selectedClip?.id)
        return ids
    }

    @discardableResult
    mutating func updateSegment(_ segmentID: String, details: StudioSegmentDetails) throws -> Bool {
        try editPlan(StudioPlanEditing.updateSegment(manifest, segmentID: segmentID, details: details),
                     selecting: selectedClip?.id)
    }

    @discardableResult
    mutating func moveSegment(_ segmentID: String, to index: Int) throws -> Bool {
        let updated = try StudioPlanEditing.moveSegment(manifest, segmentID: segmentID, to: index)
        return editPlan(updated, selecting: StudioPlanEditing.firstRunClipID(updated, segmentID: segmentID) ?? selectedClip?.id)
    }

    /// Removes a segment and its clips. Its recordings stay in the project, so this can be undone.
    @discardableResult
    mutating func removeSegment(_ segmentID: String) throws -> Bool {
        try editPlan(StudioPlanEditing.removeSegment(manifest, segmentID: segmentID), selecting: selectedClip?.id)
    }

    @discardableResult
    mutating func setSegmentInclusion(_ segmentID: String, _ inclusion: StudioSegmentInclusion) throws -> Bool {
        let updated = try StudioPlanEditing.setSegmentInclusion(manifest, segmentID: segmentID, inclusion: inclusion)
        return editPlan(updated, selecting: StudioPlanEditing.firstRunClipID(updated, segmentID: segmentID) ?? selectedClip?.id)
    }

    @discardableResult
    mutating func selectTake(_ segmentID: String, takeID: String) throws -> Bool {
        let updated = try StudioPlanEditing.selectTake(manifest, segmentID: segmentID, takeID: takeID)
        return editPlan(updated, selecting: StudioPlanEditing.firstRunClipID(updated, segmentID: segmentID) ?? selectedClip?.id)
    }

    /// Selects the first clip of a segment's run. False when the segment has nothing on the timeline.
    @discardableResult
    mutating func selectSegment(_ segmentID: String) -> Bool {
        guard let clipID = StudioPlanEditing.firstRunClipID(manifest, segmentID: segmentID) else { return false }
        selectClip(id: clipID)
        return true
    }

    /// Takes the editable parts of `updated` as one undo step, keeping the selection where it still
    /// exists. False when nothing changed.
    @discardableResult
    mutating func editPlan(_ updated: StudioProject, selecting clipID: String?) -> Bool {
        let before = editableState
        applyAutomationProject(updated)
        guard editableState != before else { return false }
        if let clipID, manifest.timeline?.clips.contains(where: { $0.id == clipID }) == true {
            selectClip(id: clipID)
        }
        return true
    }
}

extension StudioPlanEditing {
    /// Where a clip can be moved to. In a plan a clip stays inside its segment's run; segments move with
    /// `moveSegment`.
    static func clampedMoveIndex(_ index: Int, of clipID: String, in project: StudioProject) -> Int {
        guard project.plan != nil, let timeline = project.timeline,
              let clip = timeline.clips.first(where: { $0.id == clipID }), let segmentID = clip.segmentId,
              let run = runRange(timeline, segmentID: segmentID) else { return index }
        return min(max(index, run.lowerBound), run.upperBound)
    }

    /// Takes a clip off a planned timeline. Unlike an unplanned timeline, the last clip can go too,
    /// which leaves the plan with nothing recorded on its timeline.
    static func removeClip(id: String, from project: StudioProject) -> StudioProject? {
        guard project.plan != nil, var timeline = project.timeline,
              timeline.clips.contains(where: { $0.id == id }) else { return nil }
        timeline.clips.removeAll { $0.id == id }
        var result = project
        result.timeline = timeline
        return StudioPlanReconciler.reconcile(result)
    }

    /// A plan that had nothing recorded takes its root sources, and with them its canvas size and
    /// frame rate, from the first recording that lands (section 17.3 of the project format).
    static func anchoringRootSources(_ project: StudioProject, basis: StudioProject) -> StudioProject {
        guard basis.hasNoRootRecording else { return project }
        let existing = Set((basis.mediaSources ?? []).map(\.id))
        guard let first = project.mediaSources?.first(where: { !existing.contains($0.id) }) else { return project }
        var result = project
        result.sources = first.sources
        return result
    }
}
