import XCTest
@testable import TinyClips

/// Section 17.7 of the project format, against the fixture Windows is held to as well.
final class StudioSegmentExportTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Narration: Decodable { let id: String; let projectStart: Double; let sourceStart: Double; let sourceEnd: Double }
        struct Word: Decodable { let start: Double; let end: Double; let text: String }
        struct Cue: Decodable { let id: String; let start: Double; let end: Double; let text: String; let words: [Word] }
        struct Step: Decodable {
            let clips: [String]
            let transitions: [String]
            let origin: Double
            let duration: Double
            let clipStarts: [Double]
            let mediaSources: [String]
            let overlapping: [String]
            let narration: [Narration]
            let cues: [Cue]
            let mix: String
        }

        let ineligible: [String]
        let expected: [String: Step]
    }

    private func load() throws -> (StudioProject, Fixture) {
        let data = try Data(contentsOf: StudioPlanFixtures.url("segment-export.json"))
        let fixture = try JSONDecoder().decode(Fixture.self, from: data)
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        let projectData = try JSONSerialization.data(withJSONObject: try XCTUnwrap(root["project"]))
        return (try StudioJSON.makeDecoder().decode(StudioProject.self, from: projectData), fixture)
    }

    func testStepRendersOnlyItsOwnRunOnItsOwnClock() throws {
        let (project, fixture) = try load()
        let all = Set(project.timeline?.audioClips.map(\.id) ?? [])
        for name in ["intro", "step", "outro"] {
            let want = try XCTUnwrap(fixture.expected[name])
            let step = try StudioSegmentExport.build(project, segmentID: name, narrationIDs: all)
            let lane = try XCTUnwrap(step.project.timeline)
            let map = try XCTUnwrap(try StudioTimelineMap(project: step.project))

            XCTAssertEqual(lane.clips.map(\.id), want.clips, name)
            XCTAssertEqual(lane.clips.map(\.transitionIn.rawValue), want.transitions, name)
            XCTAssertEqual(step.origin, want.origin, accuracy: 1e-9, name)
            XCTAssertEqual(step.duration, want.duration, accuracy: 1e-9, name)
            XCTAssertEqual(map.duration, step.duration, accuracy: 1e-9, name)
            XCTAssertEqual(map.clips.map { ($0.projectStart * 1e9).rounded() / 1e9 }, want.clipStarts, name)
            XCTAssertEqual(step.project.mediaSources?.map(\.id), want.mediaSources, name)
            XCTAssertEqual(step.overlappingNarration.map(\.id), want.overlapping, name)

            XCTAssertEqual(lane.audioClips.count, want.narration.count, name)
            for (clip, expected) in zip(lane.audioClips, want.narration) {
                XCTAssertEqual(clip.id, expected.id, name)
                XCTAssertEqual(clip.projectStart, expected.projectStart, accuracy: 1e-9, name)
                XCTAssertEqual(clip.sourceStart, expected.sourceStart, accuracy: 1e-9, name)
                XCTAssertEqual(clip.sourceEnd, expected.sourceEnd, accuracy: 1e-9, name)
            }
            XCTAssertEqual(lane.audioSources.map(\.id), ["voice"], name)

            let cues = lane.finishedCaptions?.cues ?? []
            XCTAssertEqual(cues.count, want.cues.count, name)
            for (cue, expected) in zip(cues, want.cues) {
                XCTAssertEqual(cue.id, expected.id, name)
                XCTAssertEqual(cue.start, expected.start, accuracy: 1e-9, name)
                XCTAssertEqual(cue.end, expected.end, accuracy: 1e-9, name)
                XCTAssertEqual(cue.text, expected.text, name)
                XCTAssertEqual(cue.words.map(\.text), expected.words.map(\.text), name)
                for (word, wanted) in zip(cue.words, expected.words) {
                    XCTAssertEqual(word.start, wanted.start, accuracy: 1e-9, name)
                    XCTAssertEqual(word.end, wanted.end, accuracy: 1e-9, name)
                }
            }
            XCTAssertEqual(try StudioFinishedCaptionTrack.fingerprint(step.project), want.mix, name)
        }
    }

    func testStepLeavesOutPrivatePlanContentAndNarrationUnlessChosen() throws {
        let (project, _) = try load()
        let step = try StudioSegmentExport.build(project, segmentID: "step", narrationIDs: [])

        XCTAssertNil(step.project.plan)
        XCTAssertTrue(step.project.exports.isEmpty)
        XCTAssertTrue(step.project.timeline?.audioClips.isEmpty == true)
        XCTAssertTrue(step.project.timeline?.audioSources.isEmpty == true)
        XCTAssertTrue(step.project.mediaSources?.allSatisfy { $0.takeProjectID == nil } == true)
        let json = try StudioPlanFixtures.write(step.project)
        XCTAssertFalse(json.contains("Click the gear"))
        XCTAssertFalse(json.contains("old-clip"))
        XCTAssertFalse(json.contains("old-source"))
        XCTAssertEqual(project.timeline?.clips.count, 4)
    }

    func testOnlyAnIncludedRecordedRunIsEligible() throws {
        let (project, fixture) = try load()
        for id in fixture.ineligible {
            XCTAssertFalse(StudioSegmentExport.canExport(project, segmentID: id), id)
        }
        let excluded = try StudioPlanEditing.setSegmentInclusion(project, segmentID: "step", inclusion: .exclude)
        XCTAssertFalse(StudioSegmentExport.canExport(excluded, segmentID: "step"))
        XCTAssertTrue(StudioSegmentExport.canExport(excluded, segmentID: "outro"))
        XCTAssertThrowsError(try StudioSegmentExport.build(excluded, segmentID: "step", narrationIDs: []))
    }

    func testFinishedCaptionsNeedAReviewOfTheStepMix() throws {
        let (project, _) = try load()
        let step = try StudioSegmentExport.build(project, segmentID: "step", narrationIDs: ["n2"]).project
        XCTAssertTrue(StudioFinishedCaptionTrack.wouldDrawStale(step))

        let mix = try StudioFinishedCaptionTrack.fingerprint(step)
        let reviewed = try StudioSegmentExport.markingReviewed(step, reviewedMix: mix)
        XCTAssertFalse(StudioFinishedCaptionTrack.wouldDrawStale(reviewed))
        XCTAssertNotEqual(project.timeline?.finishedCaptions?.reviewedMix, mix)

        let withBridge = try StudioSegmentExport.build(project, segmentID: "step", narrationIDs: ["n1", "n2"]).project
        XCTAssertNotEqual(try StudioFinishedCaptionTrack.fingerprint(withBridge), mix)
        XCTAssertThrowsError(try StudioSegmentExport.markingReviewed(withBridge, reviewedMix: mix))
        XCTAssertFalse(StudioFinishedCaptionTrack.wouldDrawStale(StudioFinishedCaptionTrack.omittingForMovie(step)))
    }

    @MainActor
    func testStepMovieDrawsCaptionsOnlyWhenReviewedOrExplicitlyOmitted() throws {
        let (project, _) = try load()
        let step = try StudioSegmentExport.build(project, segmentID: "outro", narrationIDs: []).project
        XCTAssertThrowsError(try StudioViewModel.segmentMovie(step, reviewedMix: nil, omittingCaptions: false))
        let omitted = try StudioViewModel.segmentMovie(step, reviewedMix: nil, omittingCaptions: true)
        XCTAssertEqual(omitted.timeline?.finishedCaptions?.overlay.enabled, false)
        let mix = try StudioFinishedCaptionTrack.fingerprint(step)
        let reviewed = try StudioViewModel.segmentMovie(step, reviewedMix: mix, omittingCaptions: false)
        XCTAssertEqual(reviewed.timeline?.finishedCaptions?.reviewedMix, mix)
        XCTAssertEqual(reviewed.timeline?.finishedCaptions?.overlay.enabled, true)
        let omittedAfterReview = try StudioViewModel.segmentMovie(reviewed, reviewedMix: nil, omittingCaptions: true)
        XCTAssertEqual(omittedAfterReview.timeline?.finishedCaptions?.overlay.enabled, false)
    }

    @MainActor
    func testAgentStepExportNeedsAnExplicitCaptionChoice() throws {
        let (project, _) = try load()
        func code(_ params: [String: Any]) -> AutomationErrorCode? {
            do {
                _ = try AutomationCommandRouter.automationStep(project, params)
                return nil
            } catch {
                return (error as? AutomationError)?.code
            }
        }
        XCTAssertNil(try AutomationCommandRouter.automationStep(project, [:]))
        XCTAssertEqual(code(["captions": false]), .invalidParams)
        XCTAssertEqual(code(["segmentId": "later"]), .invalidParams)
        XCTAssertEqual(code(["segmentId": "step"]), .conflict)

        let step = try XCTUnwrap(try AutomationCommandRouter.automationStep(project, ["segmentId": "step", "captions": false]))
        XCTAssertEqual(step.narrationIDs, [])
        XCTAssertEqual(step.movie.timeline?.finishedCaptions?.overlay.enabled, false)
        let voiced = try XCTUnwrap(try AutomationCommandRouter.automationStep(
            project, ["segmentId": "step", "captions": false, "includeNarration": true]))
        XCTAssertEqual(voiced.narrationIDs, ["n1", "n2"])
        XCTAssertEqual(voiced.movie.timeline?.audioClips.map(\.id), ["n1", "n2"])
    }
}
