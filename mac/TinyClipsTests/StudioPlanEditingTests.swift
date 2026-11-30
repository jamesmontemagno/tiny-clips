import XCTest
@testable import TinyClips

/// The edits a plan makes to a project (studio-project-format.md section 17.5), without an editor.
final class StudioPlanEditingTests: XCTestCase {
    // The intro segment is on the timeline with take 2 active, take 1 kept; demo is excluded and wrap not recorded.
    private func stash() throws -> StudioProject {
        try StudioPlanFixtures.project("planned-with-stash.json")
    }

    private func planOnly() throws -> StudioProject {
        try StudioPlanFixtures.project("plan-only.json")
    }

    private func withIntroSplit() throws -> StudioProject {
        var project = try stash()
        project.timeline = try XCTUnwrap(StudioTimelineEditing.splitClip(id: "intro-2-clip", at: 3, in: XCTUnwrap(project.timeline)))
        return StudioPlanReconciler.reconcile(project)
    }

    private func segmentsOnTimeline(_ project: StudioProject) -> [String?] {
        (project.timeline?.clips ?? []).map(\.segmentId)
    }

    private func segment(_ project: StudioProject, _ id: String) throws -> StudioPlanSegment {
        try XCTUnwrap(project.plan?.segments.first { $0.id == id })
    }

    private func json(_ project: StudioProject) throws -> String {
        try StudioPlanFixtures.write(project)
    }

    // A recording copied into the project that no take uses yet.
    private func withNewRecording(_ project: StudioProject, _ id: String) throws -> (project: StudioProject, clip: StudioTimelineClip) {
        let stash = try stash()
        var source = try XCTUnwrap(stash.mediaSources?[1])
        source.id = id + "-source"
        source.sources.screen.file = id + "-screen.mp4"
        source.sources.camera?.file = id + "-camera.mp4"
        source.sources.events = id + "-events.json"
        var clip = try XCTUnwrap(stash.timeline?.clips.first)
        clip.id = id + "-clip"
        clip.sourceId = source.id
        clip.name = id
        clip.segmentId = nil
        clip.takeId = nil
        var result = project
        result.mediaSources = (project.mediaSources ?? []) + [source]
        return (result, clip)
    }

    private func assertInvalid(_ body: () throws -> Any, file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertThrowsError(try body(), file: file, line: line) { error in
            guard case StudioProjectError.invalidProject = error else {
                return XCTFail("Unexpected error: \(error)", file: file, line: line)
            }
        }
    }

    func testCreatePlanMakesARecordedSegmentOfEachRunFromOneRecording() throws {
        let stash = try stash()
        var intro = try XCTUnwrap(stash.timeline?.clips.first)
        intro.segmentId = nil
        intro.takeId = nil
        var introB = intro
        introB.id = "intro-b"
        var demo = try XCTUnwrap(stash.plan?.segments[1].takes[0].clips?.first)
        demo.segmentId = nil
        demo.takeId = nil
        var unplanned = stash
        unplanned.plan = nil
        unplanned.timeline = StudioTimeline(clips: [intro, introB, demo])

        let planned = try StudioPlanEditing.createPlan(unplanned)

        let segments = try XCTUnwrap(planned.plan?.segments)
        XCTAssertEqual(segments.map(\.id), ["segment-intro-2-clip", "segment-demo-clip"])
        XCTAssertEqual(segments.map(\.title), ["Intro", "demo.mp4"])
        XCTAssertTrue(segments.allSatisfy { $0.status == .recorded })
        XCTAssertEqual(segments.map { $0.takes[0].origin }, [.recorded, .imported])
        XCTAssertEqual(segmentsOnTimeline(planned), ["segment-intro-2-clip", "segment-intro-2-clip", "segment-demo-clip"])
        assertInvalid { try StudioPlanEditing.createPlan(planned) }
    }

    func testAddSegmentsGoWhereTheyAreAskedUpToFifty() throws {
        let project = try planOnly()

        let added = try StudioPlanEditing.addSegments(
            project, details: [StudioSegmentDetails(title: "A"), StudioSegmentDetails(title: "B")], at: 1
        )

        let segments = try XCTUnwrap(added.project.plan?.segments)
        XCTAssertEqual(segments.map(\.id), ["context", added.segmentIDs[0], added.segmentIDs[1], "steps", "expected"])
        XCTAssertTrue(segments.allSatisfy { $0.status == .notRecorded })
        let full = try StudioPlanEditing.addSegments(project, details: Array(repeating: StudioSegmentDetails(), count: 47)).project
        XCTAssertEqual(full.plan?.segments.count, StudioPlanTemplate.maxSegments)
        assertInvalid { try StudioPlanEditing.addSegment(full, details: StudioSegmentDetails()) }
        assertInvalid {
            try StudioPlanEditing.addSegment(
                project, details: StudioSegmentDetails(title: String(repeating: "x", count: StudioPlanTemplate.maxTitleLength + 1))
            )
        }
    }

    func testApplyTemplateAddsItsSegmentsInOrderWithNewIDs() throws {
        let template = StudioPlanTemplate(name: "Walkthrough", segments: [
            StudioPlanTemplateSegment(title: "One", script: "Say one."),
            StudioPlanTemplateSegment(title: "Two", layout: .camera),
        ])

        let applied = try StudioPlanEditing.applyTemplate(planOnly(), template: template, at: 0)
        let again = try StudioPlanEditing.applyTemplate(applied.project, template: template)

        XCTAssertEqual(applied.project.plan?.segments.map(\.title), ["One", "Two", "Context", "Steps to reproduce", "Expected vs. actual"])
        XCTAssertEqual(try segment(applied.project, applied.segmentIDs[0]).script, "Say one.")
        XCTAssertEqual(try segment(applied.project, applied.segmentIDs[1]).layout, .camera)
        XCTAssertEqual(again.project.plan?.segments.count, 7)
        XCTAssertTrue(Set(applied.segmentIDs).isDisjoint(with: again.segmentIDs))
    }

    func testUpdateSegmentChangesOnlyWhatIsPlanned() throws {
        let stash = try stash()
        let intro = try segment(stash, "intro")
        var details = StudioSegmentDetails(intro)
        details.title = "Opening"
        details.script = "New words."

        let updated = try StudioPlanEditing.updateSegment(stash, segmentID: "intro", details: details)

        let after = try segment(updated, "intro")
        XCTAssertEqual(after.title, "Opening")
        XCTAssertEqual(after.script, "New words.")
        XCTAssertEqual(after.status, .recorded)
        XCTAssertEqual(
            try json(StudioPlanEditing.updateSegment(updated, segmentID: "intro", details: StudioSegmentDetails(intro))),
            try json(stash)
        )
        XCTAssertEqual(try StudioPlanEditing.updateSegment(stash, segmentID: "intro", details: StudioSegmentDetails(intro)), stash)
        assertInvalid { try StudioPlanEditing.updateSegment(stash, segmentID: "missing", details: StudioSegmentDetails()) }
    }

    func testCameraSegmentKeepsItsModeAndDropsDisplayWindowAndRegion() throws {
        let stash = try stash()
        var details = StudioSegmentDetails(try segment(stash, "intro"))
        details.capture = StudioPlanCapture(
            mode: .camera,
            display: StudioPlanDisplay(name: "Studio Display"),
            window: StudioPlanWindow(appName: "Safari"),
            region: StudioPlanRegion(x: 0.9, y: 0.9, width: 0.5, height: 0.5)
        )

        let updated = try StudioPlanEditing.updateSegment(stash, segmentID: "intro", details: details)

        XCTAssertEqual(try segment(updated, "intro").capture, StudioPlanCapture(mode: .camera))

        details.capture = StudioPlanCapture(mode: .region, region: StudioPlanRegion(x: 0.9, y: 0.9, width: 0.5, height: 0.5))
        assertInvalid { try StudioPlanEditing.updateSegment(stash, segmentID: "intro", details: details) }
    }

    func testMoveSegmentTakesItsClipsAlong() throws {
        let both = try StudioPlanEditing.setSegmentInclusion(withIntroSplit(), segmentID: "demo", inclusion: .include)
        XCTAssertEqual(segmentsOnTimeline(both), ["intro", "intro", "demo"])

        let moved = try StudioPlanEditing.moveSegment(both, segmentID: "demo", to: 0)

        XCTAssertEqual(moved.plan?.segments.map(\.id), ["demo", "intro", "wrap"])
        XCTAssertEqual(segmentsOnTimeline(moved), ["demo", "intro", "intro"])
        XCTAssertEqual(try StudioPlanEditing.moveSegment(moved, segmentID: "wrap", to: 99).plan?.segments.map(\.id), ["demo", "intro", "wrap"])
        XCTAssertEqual(try StudioPlanEditing.moveSegment(moved, segmentID: "demo", to: -4), moved)
    }

    func testRemoveSegmentTakesItsClipsOffAndKeepsItsRecordings() throws {
        let removed = try StudioPlanEditing.removeSegment(stash(), segmentID: "intro")

        XCTAssertEqual(removed.plan?.segments.map(\.id), ["demo", "wrap"])
        XCTAssertEqual(removed.timeline?.clips.isEmpty, true)
        XCTAssertEqual(removed.mediaSources?.map(\.id), try stash().mediaSources?.map(\.id))
    }

    func testSkippingASegmentKeepsItsTakeAndIncludingItPutsItBack() throws {
        let stash = try stash()

        let skipped = try StudioPlanEditing.setSegmentInclusion(stash, segmentID: "intro", inclusion: .skip)

        let intro = try segment(skipped, "intro")
        XCTAssertEqual(intro.status, .skipped)
        XCTAssertEqual(skipped.timeline?.clips.isEmpty, true)
        XCTAssertEqual(intro.takes.first { $0.id == "take-intro-2" }?.clips?.map(\.id), ["intro-2-clip"])
        XCTAssertEqual(try StudioPlanEditing.setSegmentInclusion(skipped, segmentID: "intro", inclusion: .skip), skipped)

        let included = try StudioPlanEditing.setSegmentInclusion(skipped, segmentID: "intro", inclusion: .include)

        XCTAssertEqual(try json(included), try json(stash))
        let excluded = try StudioPlanEditing.setSegmentInclusion(stash, segmentID: "wrap", inclusion: .exclude)
        let unrecorded = try StudioPlanEditing.setSegmentInclusion(excluded, segmentID: "wrap", inclusion: .include)
        XCTAssertEqual(try segment(excluded, "wrap").status, .excluded)
        XCTAssertEqual(try segment(unrecorded, "wrap").status, .notRecorded)
    }

    func testSelectTakeSwapsTheTakeOnTheTimeline() throws {
        let stash = try stash()

        let first = try StudioPlanEditing.selectTake(stash, segmentID: "intro", takeID: "take-intro-1")

        let clips = try XCTUnwrap(first.timeline?.clips)
        XCTAssertEqual(clips.count, 1)
        XCTAssertEqual(clips[0].id, "intro-1-clip")
        XCTAssertEqual(clips[0].takeId, "take-intro-1")
        XCTAssertEqual(clips[0].edits.trimStart, 0.5)
        let intro = try segment(first, "intro")
        XCTAssertEqual(intro.activeTakeId, "take-intro-1")
        XCTAssertEqual(intro.takes.first { $0.id == "take-intro-2" }?.clips?.map(\.id), ["intro-2-clip"])
        XCTAssertEqual(try json(StudioPlanEditing.selectTake(first, segmentID: "intro", takeID: "take-intro-2")), try json(stash))
        assertInvalid { try StudioPlanEditing.selectTake(stash, segmentID: "intro", takeID: "take-missing") }
        XCTAssertEqual(
            try segment(StudioPlanEditing.selectTake(stash, segmentID: "demo", takeID: "take-demo-1"), "demo").activeTakeId,
            "take-demo-1"
        )
    }

    func testDeletingThePlayingTakePutsTheNextNewestOnTheTimelineAndDropsItsRecording() throws {
        let deleted = try StudioPlanEditing.deleteTake(stash(), segmentID: "intro", takeID: "take-intro-2")

        XCTAssertEqual(deleted.removedSourceIDs, ["intro-2-source"])
        XCTAssertEqual(deleted.project.mediaSources?.map(\.id), ["intro-1-source", "demo-source"])
        let clips = try XCTUnwrap(deleted.project.timeline?.clips)
        XCTAssertEqual(clips.map(\.id), ["intro-1-clip"])
        XCTAssertEqual(clips.first?.takeId, "take-intro-1")
        let intro = try segment(deleted.project, "intro")
        XCTAssertEqual(intro.status, .recorded)
        XCTAssertEqual(intro.activeTakeId, "take-intro-1")
        XCTAssertEqual(deleted.project.sources.screen.file, "intro-1-screen.mp4")
    }

    func testDeletingTheRecordingThatAnchorsTheProjectMovesTheAnchor() throws {
        let deleted = try StudioPlanEditing.deleteTake(stash(), segmentID: "intro", takeID: "take-intro-1")

        XCTAssertEqual(deleted.removedSourceIDs, ["intro-1-source"])
        XCTAssertEqual(deleted.project.timeline?.clips.map(\.id), ["intro-2-clip"])
        XCTAssertEqual(deleted.project.sources.screen.file, "intro-2-screen.mp4")
        XCTAssertEqual(deleted.project.sources.camera?.file, "intro-2-camera.mp4")
    }

    func testDeletingTheOnlyTakeLeavesAPlanWithNothingRecorded() throws {
        let recording = try withNewRecording(planOnly(), "context")
        var landed = try StudioPlanEditing.landTake(
            recording.project, segmentID: "context", clips: [recording.clip], origin: .imported, createdAt: StudioPlanFixtures.now
        )
        landed.project.sources = try XCTUnwrap(landed.project.mediaSources?.first?.sources)
        XCTAssertFalse(landed.project.isPlanOnly)

        let deleted = try StudioPlanEditing.deleteTake(landed.project, segmentID: "context", takeID: landed.takeID)

        XCTAssertEqual(deleted.removedSourceIDs, ["context-source"])
        XCTAssertEqual(deleted.project.mediaSources?.isEmpty, true)
        XCTAssertEqual(deleted.project.timeline?.clips.isEmpty, true)
        let context = try segment(deleted.project, "context")
        XCTAssertEqual(context.status, .notRecorded)
        XCTAssertNil(context.activeTakeId)
        XCTAssertTrue(deleted.project.isPlanOnly)
        XCTAssertEqual(try StudioPlanFixtures.read(json(deleted.project)), deleted.project)
    }

    func testLandTakeMakesANewActiveTakeAndKeepsTheOneBefore() throws {
        let recording = try withNewRecording(stash(), "retake")

        let landed = try StudioPlanEditing.landTake(
            recording.project, segmentID: "intro", clips: [recording.clip], origin: .recorded, createdAt: StudioPlanFixtures.now
        )

        let intro = try segment(landed.project, "intro")
        XCTAssertEqual(intro.takes.map(\.id), ["take-intro-1", "take-intro-2", landed.takeID])
        let take = try XCTUnwrap(intro.takes.last)
        XCTAssertEqual(take.name, "Take 3")
        XCTAssertEqual(take.origin, .recorded)
        XCTAssertEqual(take.createdAt, StudioPlanFixtures.now)
        XCTAssertEqual(take.sourceIds, ["retake-source"])
        XCTAssertEqual(intro.activeTakeId, landed.takeID)
        let clips = try XCTUnwrap(landed.project.timeline?.clips)
        XCTAssertEqual(clips.count, 1)
        XCTAssertEqual(clips[0].id, "retake-clip")
        XCTAssertEqual(clips[0].name, "Intro")
        XCTAssertEqual(clips[0].segmentId, "intro")
        XCTAssertEqual(clips[0].takeId, landed.takeID)
        XCTAssertEqual(intro.takes[1].clips?.map(\.id), ["intro-2-clip"])

        let wrap = try StudioPlanEditing.landTake(
            recording.project, segmentID: "wrap", clips: [recording.clip], origin: .imported, createdAt: StudioPlanFixtures.now
        ).project
        XCTAssertEqual(segmentsOnTimeline(wrap), ["intro", "wrap"])
        XCTAssertEqual(try segment(wrap, "wrap").status, .recorded)
        assertInvalid {
            try StudioPlanEditing.landTake(
                self.stash(), segmentID: "intro", clips: [recording.clip], origin: .recorded, createdAt: StudioPlanFixtures.now
            )
        }
    }

    func testPlaceImportsGivesEachImportASegmentAtTheEdgeOfARun() throws {
        let recording = try withNewRecording(withIntroSplit(), "extra")

        let after = try StudioPlanEditing.placeImports(recording.project, imported: [recording.clip], at: 1, createdAt: StudioPlanFixtures.now)
        let before = try StudioPlanEditing.placeImports(recording.project, imported: [recording.clip], at: 0, createdAt: StudioPlanFixtures.now)

        let added = try XCTUnwrap(after.plan?.segments.last)
        XCTAssertEqual(segmentsOnTimeline(after), ["intro", "intro", added.id])
        XCTAssertEqual(added.title, "extra")
        XCTAssertEqual(added.status, .recorded)
        XCTAssertEqual(added.takes.first?.origin, .recorded)
        XCTAssertEqual(segmentsOnTimeline(before).first, before.plan?.segments.first?.id)
        XCTAssertEqual(before.plan?.segments[1].id, "intro")
    }

    func testAnInsertionIndexInsideARunMovesToItsEnd() {
        let clips = [
            StudioTimelineClip(id: "a", sourceId: "s", sourceStart: 0, sourceEnd: 1, segmentId: "one"),
            StudioTimelineClip(id: "b", sourceId: "s", sourceStart: 0, sourceEnd: 1, segmentId: "one"),
            StudioTimelineClip(id: "c", sourceId: "s", sourceStart: 0, sourceEnd: 1, segmentId: "two"),
        ]
        for (index, expected) in [(-5, 0), (0, 0), (1, 2), (2, 2), (99, 3)] {
            XCTAssertEqual(StudioPlanEditing.snapInsertionIndex(clips, index), expected, "\(index)")
        }
    }

    func testAProjectTimeInsideARunGoesToItsNearerEdge() throws {
        let project = try withIntroSplit()
        for (time, expected) in [(1.0, 0), (2.0, 0), (4.0, 2), (5.0, 2)] {
            XCTAssertEqual(try StudioPlanEditing.insertionIndex(atProjectTime: time, in: project), expected, "\(time)")
        }
    }

    func testRunRangeAndFirstClipOfASegment() throws {
        let project = try withIntroSplit()

        XCTAssertEqual(StudioPlanEditing.runRange(try XCTUnwrap(project.timeline), segmentID: "intro"), 0...1)
        XCTAssertNil(StudioPlanEditing.runRange(try XCTUnwrap(project.timeline), segmentID: "wrap"))
        XCTAssertEqual(StudioPlanEditing.firstRunClipID(project, segmentID: "intro"), "intro-2-clip")
    }
}
