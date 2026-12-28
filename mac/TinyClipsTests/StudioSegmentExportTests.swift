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

    func testStepLeavesOutMusic() throws {
        var (project, _) = try load()
        var song = try XCTUnwrap(project.timeline?.audioClips.first)
        song.id = "song"
        song.music = StudioMusicSettings(fadeIn: 1)
        project.timeline?.audioClips.append(song)
        let all = Set(project.timeline?.audioClips.map(\.id) ?? [])
        let step = try StudioSegmentExport.build(project, segmentID: "step", narrationIDs: all)
        XCTAssertFalse(step.overlappingNarration.contains { $0.id == "song" })
        XCTAssertFalse(step.project.timeline?.audioClips.contains(where: \.isMusic) ?? true)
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

    func testSavedHighlightSurvivesEarlierTrimButNotSameLengthRetake() throws {
        var (project, _) = try load()
        let step = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        let highlight = try StudioSegmentExport.makeHighlight(step, id: "picker", name: " Open the picker ", range: 0.5..<2.5)
        project.plan?.segments[1].highlights = [highlight]
        project = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(StudioPlanFixtures.write(project).utf8))
        XCTAssertEqual(project.plan?.segments[1].highlights, [highlight])
        XCTAssertEqual(highlight.name, "Open the picker")
        XCTAssertEqual(highlight.start, .init(clipId: "c2", sourceTime: 0.5))
        XCTAssertEqual(highlight.end, .init(clipId: "c3", sourceTime: 5))

        project.timeline?.clips[0].sourceEnd = 2
        let shortened = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        XCTAssertNotEqual(shortened.origin, step.origin)
        XCTAssertEqual(StudioSegmentExport.highlightRange(shortened, highlight: highlight), 0.5..<2.5)

        project.plan?.segments[1].takes[0].clips?[0].sourceEnd = step.duration
        let switched = try StudioPlanEditing.selectTake(project, segmentID: "step", takeID: "take-step-1")
        let newStep = try XCTUnwrap(StudioSegmentExport.find(switched, segmentID: "step"))
        XCTAssertEqual(newStep.duration, step.duration)
        XCTAssertNil(StudioSegmentExport.highlightRange(newStep, highlight: highlight))
        XCTAssertEqual(switched.plan?.segments[1].highlights, [highlight])
        let restored = try StudioPlanEditing.selectTake(switched, segmentID: "step", takeID: step.takeID)
        let restoredStep = try XCTUnwrap(StudioSegmentExport.find(restored, segmentID: "step"))
        XCTAssertEqual(StudioSegmentExport.highlightRange(restoredStep, highlight: highlight), 0.5..<2.5)
    }

    func testHighlightBoundariesChooseTheCorrectSidesOfCuts() throws {
        var (project, _) = try load()
        project.timeline?.clips[1].edits.cuts = [.init(start: 0.5, end: 1)]
        project.timeline?.clips[2].transitionIn = .cut
        let step = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        let beforeCut = try StudioSegmentExport.makeHighlight(step, id: "before", name: "Before", range: 0..<0.5)
        let betweenCuts = try StudioSegmentExport.makeHighlight(step, id: "between", name: "Between", range: 0.5..<1.5)
        let afterCut = try StudioSegmentExport.makeHighlight(step, id: "after", name: "After", range: 1.5..<step.duration)
        XCTAssertEqual(beforeCut.end, .init(clipId: "c2", sourceTime: 0.5))
        XCTAssertEqual(betweenCuts.start, .init(clipId: "c2", sourceTime: 1))
        XCTAssertEqual(betweenCuts.end, .init(clipId: "c2", sourceTime: 2))
        XCTAssertEqual(afterCut.start, .init(clipId: "c3", sourceTime: 4))
        XCTAssertEqual(StudioSegmentExport.highlightRange(step, highlight: betweenCuts), 0.5..<1.5)

        project.timeline?.clips[1].edits.cuts = [.init(start: 0.25, end: 1)]
        let trimmed = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        XCTAssertNil(StudioSegmentExport.highlightRange(trimmed, highlight: beforeCut))
        XCTAssertEqual(StudioSegmentExport.highlightRange(trimmed, highlight: betweenCuts), 0.25..<1.25)
    }

    func testDemoKitRetryDoesNotReplaceSavedOutputsOrARacedDestination() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: folder) }
        let movie = try StudioDemoKitFiles.destination(in: folder, filename: "Demo.mp4")
        try StudioDemoKitFiles.write(Data("saved next to the GIF".utf8), to: movie)
        let loop = try StudioDemoKitFiles.destination(in: folder, filename: "Loop.gif")
        try Data("existing GIF".utf8).write(to: loop.url, options: .withoutOverwriting)
        let fitted = Data("new GIF".utf8)
        XCTAssertThrowsError(try StudioDemoKitFiles.write(fitted, to: loop))
        let retry = try StudioDemoKitFiles.destination(in: folder, filename: "Loop.gif")
        try StudioDemoKitFiles.write(fitted, to: retry)
        XCTAssertNotEqual(retry.url, loop.url)
        XCTAssertEqual(try Data(contentsOf: retry.url), fitted)
        XCTAssertEqual(try Data(contentsOf: loop.url), Data("existing GIF".utf8))
        XCTAssertEqual(try Data(contentsOf: movie.url), Data("saved next to the GIF".utf8))
    }

    func testDemoKitDoesNotApproveStaleLoopCaptionsOrLoseRetakenHighlight() throws {
        var (project, _) = try load()
        let step = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        let highlight = try StudioSegmentExport.makeHighlight(step, id: "picker", name: "Picker", range: 0.5..<2.5)
        project.plan?.segments[1].highlights = [highlight]
        let root = FileManager.default.temporaryDirectory
        let paths = StudioProjectPaths(id: project.id, projectDirectory: root, projectJSONURL: root,
                                      screenURL: root, cameraURL: nil, eventsURL: root, posterURL: root)
        let snapshot = StudioDemoKitSnapshot(project: project, events: StudioEvents(), paths: paths)
        let loop = try XCTUnwrap(snapshot.loops.first { $0.id.highlight == highlight.id })
        XCTAssertTrue(StudioFinishedCaptionTrack.wouldDrawStale(loop.source))
        XCTAssertEqual(loop.movie().timeline?.finishedCaptions?.overlay.enabled, false)

        var saved = project
        saved.modifiedAt = saved.modifiedAt.addingTimeInterval(1)
        XCTAssertEqual(snapshot, StudioDemoKitSnapshot(project: saved, events: StudioEvents(), paths: paths))
        let retaken = try StudioPlanEditing.selectTake(project, segmentID: "step", takeID: "take-step-1")
        let updated = StudioDemoKitSnapshot(project: retaken, events: StudioEvents(), paths: paths)
        XCTAssertNotEqual(snapshot, updated)
        XCTAssertNotNil(updated.loops.first { $0.id.highlight == highlight.id }?.problem)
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
