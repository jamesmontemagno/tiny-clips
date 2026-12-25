import XCTest
@testable import TinyClips

/// Section 17 of the project format, against the fixtures Windows is held to as well.
final class StudioPlanTests: XCTestCase {
    func testChapterReviewUsesThePlaybackLaneNotThePlanOrTakeStash() throws {
        let stash = try StudioPlanFixtures.project("planned-with-stash.json")
        let review = try chapters(stash)
        XCTAssertEqual(StudioPlanChapters.preview(review.rows.map { ($0, $0.suggestedTitle, true) }).text, "00:00 Intro")
        XCTAssertEqual(review.rows.map(\.clipID), ["intro-2-clip"])
        XCTAssertTrue(try chapters(StudioPlanFixtures.project("plan-only.json")).rows.isEmpty)

        let split = try StudioJSON.makeDecoder().decode(ReconcileFixture.self,
            from: Data(contentsOf: StudioPlanFixtures.url("reconcile/reorder-and-split.json"))).project
        let rows = try chapters(split).rows
        XCTAssertEqual(rows.map(\.suggestedTitle), ["Demo", "Intro", "Demo"])
        XCTAssertEqual(rows.map(\.start), [0, 4, 16])
        XCTAssertEqual(rows.map(\.end), [4, 16, 21])
        XCTAssertEqual(Set(rows.map(\.id)).count, 3)
        XCTAssertNil(try StudioPlanChapters(manifest: split, map: StudioTimelineMap(project: stash)))
    }

    func testPlanHighlightsAndAnchorsPreserveUnknownProperties() throws {
        struct Fixture: Decodable {
            let project: StudioProject
        }
        let fixture = try JSONDecoder().decode(
            Fixture.self,
            from: Data(contentsOf: StudioPlanFixtures.url("highlights.json"))
        )
        let project = fixture.project
        let highlight = try XCTUnwrap(project.plan?.segments.first?.highlights.first)
        XCTAssertEqual(highlight.extra["futureHighlightField"], .object(["version": .number(2)]))
        XCTAssertEqual(highlight.start.extra["futureAnchorField"], .string("in"))
        XCTAssertEqual(highlight.end.extra["futureAnchorField"], .string("out"))

        let encoded = try StudioPlanFixtures.write(project)
        let roundTrip = try StudioPlanFixtures.read(encoded)
        let restored = try XCTUnwrap(roundTrip.plan?.segments.first?.highlights.first)
        XCTAssertEqual(restored, highlight)
        XCTAssertEqual(restored.start.extra["futureAnchorField"], .string("in"))
        XCTAssertEqual(restored.end.extra["futureAnchorField"], .string("out"))
    }

    func testChapterReviewUsesEditedJoinBoundariesAndProtectsPublicLabels() throws {
        var source = try StudioPlanFixtures.project("../timeline/narration.json")
        var lane = try XCTUnwrap(source.timeline)
        var next = try XCTUnwrap(source.mediaSources?.first)
        next.id = "second-screen"
        source.mediaSources?.append(next)
        lane.clips[0].name = "Intro"
        lane.clips[1].sourceId = next.id
        lane.clips[1].name = "Private.mov"
        source.timeline = lane
        var project = try StudioPlanEditing.createPlan(source)
        let review = try chapters(project)
        XCTAssertEqual(review.rows.map(\.start), [0, 2.5])
        XCTAssertEqual(review.rows.map(\.end), [2.5, 4])
        let first = review.rows[0]
        let second = review.rows[1]
        XCTAssertEqual(second.suggestedTitle, "")
        XCTAssertEqual(StudioPlanChapters.preview([(first, "Intro", true), (second, #"C:\private\Demo"#, true)]).text, "")
        XCTAssertEqual(StudioPlanChapters.preview([(first, "Intro", true), (second, "Connect\nthe device", true)]).text,
                       "00:00 Intro\n00:02.500 Connect the device")
        XCTAssertEqual(StudioPlanChapters.preview([(first, "", false), (second, "Connect", true)]).text, "00:02.500 Connect")
        let near = StudioPlanChapter(id: second.id, takeID: second.takeID, clipID: second.clipID,
                                     start: 0.0004, end: second.end, workingTitle: "Demo")
        XCTAssertEqual(StudioPlanChapters.preview([(first, "Intro", true), (near, "Demo", true)]).text, "")
        XCTAssertEqual(StudioPlanChapters.formatTime(3599.9996), "01:00:00")

        project.timeline?.clips[1].transitionIn = .fadeThroughBlack
        XCTAssertEqual(try chapters(project).rows[1].start, 3)
    }

    private func chapters(_ project: StudioProject) throws -> StudioPlanChapters {
        try XCTUnwrap(StudioPlanChapters(manifest: project, map: StudioTimelineMap(project: project)))
    }

    func testChapterTitlesAcceptDecimalsAndVersionsWithoutCopyingFileLikeLabels() throws {
        struct Cases: Decodable {
            let accepted: [String]
            let blocked: [String]
        }
        let cases = try JSONDecoder().decode(Cases.self, from: Data(contentsOf: StudioPlanFixtures.url("chapter-titles.json")))
        func chapter(_ title: String) -> StudioPlanChapter {
            StudioPlanChapter(id: "segment", takeID: "take", clipID: "clip", start: 0, end: 1, workingTitle: title)
        }
        for title in cases.accepted {
            let preview = StudioPlanChapters.preview([(chapter(""), title, true)])
            XCTAssertEqual(preview.text, "00:00 \(title)")
            XCTAssertNil(preview.message)
        }
        for title in cases.blocked {
            XCTAssertEqual(chapter(title).suggestedTitle, "", title)
            let preview = StudioPlanChapters.preview([(chapter(""), title, true)])
            XCTAssertEqual(preview.text, "", title)
            XCTAssertEqual(preview.message, "Replace blank or file-like titles, or leave them out.", title)
        }
    }

    func testReconcileFixturesMatchTheirExpectedPlanAndTimeline() throws {
        let files = try StudioPlanFixtures.files(in: "reconcile")
        XCTAssertEqual(files.count, 4)

        for file in files {
            let fixture = try StudioJSON.makeDecoder().decode(ReconcileFixture.self, from: Data(contentsOf: file))
            let name = file.lastPathComponent
            assertMatches(fixture.expected, fixture.project, name)

            let written = try StudioPlanFixtures.write(fixture.project)
            assertMatches(fixture.expected, try StudioPlanFixtures.read(written), name + " after writing")
            XCTAssertEqual(written, try StudioPlanFixtures.write(StudioPlanReconciler.reconcile(fixture.project)), name)
        }
    }

    func testInvalidFixturesAreRejected() throws {
        let files = try StudioPlanFixtures.files(in: "invalid")
        XCTAssertEqual(files.count, 4)

        for file in files {
            XCTAssertThrowsError(try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: file)), file.lastPathComponent)
        }
    }

    func testPlannedProjectFixtureReadsItsPlanAndSurvivesARewrite() throws {
        let project = try StudioPlanFixtures.project("planned-with-stash.json")
        let raw = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: Data(contentsOf: StudioPlanFixtures.url("planned-with-stash.json")))
        guard case .object(let planJSON)? = raw["plan"], case .array(let segmentsJSON)? = planJSON["segments"] else {
            return XCTFail("The fixture has no plan.")
        }

        let plan = try XCTUnwrap(project.plan)
        XCTAssertEqual(plan.segments.count, segmentsJSON.count)
        for (segment, json) in zip(plan.segments, segmentsJSON) {
            guard case .object(let fields) = json else { return XCTFail("Segment is not an object.") }
            XCTAssertEqual(.string(segment.id), fields["id"])
            XCTAssertEqual(.string(segment.status.rawValue), fields["status"] ?? .string("notRecorded"))
            XCTAssertEqual(segment.activeTakeId.map(StudioJSONValue.string) ?? .null, fields["activeTakeId"] ?? .null)
            guard case .array(let takesJSON)? = fields["takes"] else { return XCTFail("Segment has no takes.") }
            XCTAssertEqual(segment.takes.count, takesJSON.count)
            for (take, takeJSON) in zip(segment.takes, takesJSON) {
                guard case .object(let takeFields) = takeJSON else { return XCTFail("Take is not an object.") }
                XCTAssertEqual(.string(take.id), takeFields["id"])
                if case .array(let clips)? = takeFields["clips"] {
                    XCTAssertEqual(take.clips?.map(\.id), clips.compactMap { clip -> String? in
                        guard case .object(let clipFields) = clip, case .string(let id)? = clipFields["id"] else { return nil }
                        return id
                    })
                } else {
                    XCTAssertNil(take.clips)
                }
            }
        }

        let intro = plan.segments[0]
        XCTAssertEqual(intro.notes, "Keep it under 20 seconds.")
        XCTAssertEqual(intro.capture?.mode, .screen)
        XCTAssertEqual(intro.capture?.display?.name, "Built-in Display")
        XCTAssertEqual(intro.recording?.camera, true)
        XCTAssertEqual(intro.layout, .bubble)
        XCTAssertEqual(intro.takes[0].clips?[0].edits.trimStart, 0.5)
        let wrap = plan.segments[2]
        XCTAssertEqual(wrap.capture?.region?.width, 0.5)
        XCTAssertEqual(wrap.recording?.microphoneDevice, "USB Microphone")
        XCTAssertEqual(wrap.recording?.systemAudio, false)

        let written = try StudioPlanFixtures.write(project)
        XCTAssertEqual(try StudioPlanFixtures.write(StudioPlanFixtures.read(written)), written)
    }

    func testPlanOnlyFixtureHasNoMediaAndWritesEmptyCollections() throws {
        let project = try StudioPlanFixtures.project("plan-only.json")

        XCTAssertEqual(project.mediaSources, [])
        XCTAssertEqual(project.timeline?.clips, [])
        XCTAssertEqual(project.plan?.segments.map(\.id), ["context", "steps", "expected"])
        XCTAssertTrue(project.plan?.segments.allSatisfy { $0.status == .notRecorded } ?? false)
        XCTAssertTrue(project.isPlanOnly)
        XCTAssertEqual(project.openPlanSegments.count, 3)

        let written = try StudioJSON.makeDecoder().decode([String: StudioJSONValue].self, from: Data(StudioPlanFixtures.write(project).utf8))
        XCTAssertEqual(written["mediaSources"], .array([]))
        XCTAssertEqual(written["timeline"], .object(["clips": .array([])]))
    }

    func testAPlanWithoutMediaOrTimelineReads() throws {
        let project = try StudioPlanFixtures.read(#"{"schemaVersion":2,"id":"p","plan":{"segments":[{"id":"a","title":"A"}]}}"#)

        XCTAssertEqual(project.mediaSources, [])
        XCTAssertEqual(project.timeline?.clips, [])
        XCTAssertEqual(project.plan?.segments.map(\.title), ["A"])
        XCTAssertEqual(project.plan?.segments[0].takes, [])
        XCTAssertTrue(project.isPlanOnly)
    }

    func testCameraCaptureModeRoundTripsAndAnUnknownModeReadsAsAsk() throws {
        let json = """
        {"schemaVersion":2,"id":"p","plan":{"segments":[
          {"id":"a","title":"A","capture":{"mode":"camera"}},
          {"id":"b","title":"B","capture":{"mode":"hologram"}}]}}
        """

        let project = try StudioPlanFixtures.read(json)

        XCTAssertEqual(project.plan?.segments[0].capture?.mode, .camera)
        XCTAssertEqual(project.plan?.segments[1].capture?.mode, .ask)
        let written = try StudioPlanFixtures.write(project)
        XCTAssertEqual(try StudioPlanFixtures.read(written).plan?.segments[0].capture?.mode, .camera)
    }

    func testMalformedPlansAreRejected() {
        let cases = [
            #"{"schemaVersion":1,"id":"p","sources":{"screen":{"file":"s.mp4","width":2,"height":2,"duration":1}},"plan":{"segments":[]}}"#,
            #"{"schemaVersion":2,"id":"p","plan":[]}"#,
            #"{"schemaVersion":2,"id":"p","plan":{"segments":[{"id":"  ","title":"A"}]}}"#,
            #"{"schemaVersion":2,"id":"p","plan":{"segments":{}}}"#,
            #"{"schemaVersion":2,"id":"p","mediaSources":{},"plan":{"segments":[]}}"#,
            """
            {"schemaVersion":2,"id":"p","mediaSources":[{"id":"x","kind":"flatVideo","sources":{"screen":{"file":"x.mp4","width":2,"height":2,"duration":1}}}],
             "timeline":{"clips":[]},"plan":{"segments":[{"id":"s","title":"S","takes":[{"id":"t","sourceIds":["x"],
             "clips":[{"id":"x","sourceId":"x","sourceStart":0,"sourceEnd":1}]}]}]}}
            """,
        ]
        for json in cases {
            XCTAssertThrowsError(try StudioPlanFixtures.read(json), json)
        }
    }

    func testARunTaggedWithATakeIDGetsItsOwnSegment() throws {
        let project = try StudioPlanFixtures.read("""
        {
          "schemaVersion": 2, "id": "p", "modifiedAt": "2026-11-22T08:00:00Z",
          "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 4 } },
          "mediaSources": [{ "id": "a-source", "kind": "flatVideo", "sources": { "screen": { "file": "a.mp4", "width": 2, "height": 2, "duration": 4 } } }],
          "timeline": { "clips": [
            { "id": "a-clip", "sourceId": "a-source", "name": "A", "segmentId": "t1", "sourceStart": 0, "sourceEnd": 2 },
            { "id": "b-clip", "sourceId": "a-source", "name": "B", "segmentId": "t1", "sourceStart": 2, "sourceEnd": 4 }
          ] },
          "plan": { "segments": [{ "id": "s1", "title": "One", "status": "notRecorded",
            "takes": [{ "id": "t1", "name": "Take 1", "origin": "recorded", "sourceIds": ["a-source"] }] }] }
        }
        """)

        let segments = try XCTUnwrap(project.plan?.segments)
        XCTAssertEqual(segments.map(\.id), ["s1", "segment-a-clip"])
        XCTAssertEqual(segments[1].status, .recorded)
        XCTAssertEqual(segments[1].activeTakeId, "take-a-clip")
        for clip in project.timeline?.clips ?? [] {
            XCTAssertEqual(clip.segmentId, "segment-a-clip")
            XCTAssertEqual(clip.takeId, "take-a-clip")
        }
        XCTAssertEqual(segments[1].takes[0].createdAt, project.modifiedAt)
    }

    func testRemovingEveryClipLeavesAnEmptyPlannedTimeline() throws {
        var project = try StudioPlanFixtures.project("planned-with-stash.json")
        project.timeline?.clips = []

        let emptied = try StudioPlanFixtures.read(StudioPlanFixtures.write(project))

        XCTAssertEqual(emptied.timeline?.clips, [])
        let intro = try XCTUnwrap(emptied.plan?.segments[0])
        XCTAssertEqual(intro.status, .notRecorded)
        XCTAssertNil(intro.activeTakeId)
        XCTAssertEqual(intro.takes.count, 2)
        XCTAssertEqual(emptied.mediaSources?.count, 3)
        XCTAssertTrue(emptied.isPlanOnly)
    }

    func testNextTakeNumberFollowsTheHighestNumberedTake() {
        func next(_ names: [String]) -> Int64 {
            StudioPlanReconciler.nextTakeNumber(names.enumerated().map { StudioPlanTake(id: "t\($0.offset)", name: $0.element) })
        }

        XCTAssertEqual(next([]), 1)
        XCTAssertEqual(next(["Take 1", "Take 3", "Intro"]), 4)
        XCTAssertEqual(next(["Take 02", "take 9", "Take 9 again"]), 3)
    }

    // MARK: - Helpers

    private func assertMatches(_ expected: ReconcileExpected, _ project: StudioProject, _ name: String) {
        guard let segments = project.plan?.segments else { return XCTFail("\(name): no plan") }
        XCTAssertEqual(segments.map(\.id), expected.segments.map(\.id), name)
        for (actual, want) in zip(segments, expected.segments) {
            let label = "\(name) segment \(want.id)"
            if let title = want.title { XCTAssertEqual(actual.title, title, label) }
            XCTAssertEqual(actual.status.rawValue, want.status, label)
            XCTAssertEqual(actual.activeTakeId, want.activeTakeId, label)
            XCTAssertEqual(actual.takes.map(\.id), want.takes.map(\.id), label)
            for (take, wantTake) in zip(actual.takes, want.takes) {
                let takeLabel = "\(label) take \(wantTake.id)"
                if let takeName = wantTake.name { XCTAssertEqual(take.name, takeName, takeLabel) }
                if let origin = wantTake.origin { XCTAssertEqual(take.origin.rawValue, origin, takeLabel) }
                if let sourceIds = wantTake.sourceIds { XCTAssertEqual(take.sourceIds, sourceIds, takeLabel) }
                if let stashed = wantTake.stashedClipIds {
                    XCTAssertEqual(take.clips?.map(\.id), stashed, takeLabel)
                    for clip in take.clips ?? [] {
                        XCTAssertEqual(clip.segmentId, actual.id, takeLabel)
                        XCTAssertEqual(clip.takeId, take.id, takeLabel)
                    }
                } else {
                    XCTAssertNil(take.clips, takeLabel)
                }
            }
        }
        let clips = project.timeline?.clips ?? []
        XCTAssertEqual(clips.map(\.id), expected.clips.map(\.id), name)
        for (clip, want) in zip(clips, expected.clips) {
            XCTAssertEqual(clip.segmentId, want.segmentId, "\(name) clip \(want.id)")
            XCTAssertEqual(clip.takeId, want.takeId, "\(name) clip \(want.id)")
        }
    }
}

/// The shared plan fixtures, read from the repository.
enum StudioPlanFixtures {
    static let repositoryRoot = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent()
    static let root = repositoryRoot.appendingPathComponent("shared/studio/fixtures/plan", isDirectory: true)
    static let builtInTemplates = repositoryRoot.appendingPathComponent("shared/studio/templates", isDirectory: true)
    static let now = Date(timeIntervalSince1970: 1_795_251_600)

    static func url(_ name: String) -> URL {
        root.appendingPathComponent(name)
    }

    static func files(in folder: String) throws -> [URL] {
        try FileManager.default.contentsOfDirectory(at: root.appendingPathComponent(folder, isDirectory: true), includingPropertiesForKeys: nil)
            .filter { $0.pathExtension == "json" }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
    }

    static func project(_ name: String) throws -> StudioProject {
        try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(contentsOf: url(name)))
    }

    static func read(_ json: String) throws -> StudioProject {
        try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(json.utf8))
    }

    static func write(_ project: StudioProject) throws -> String {
        String(decoding: try StudioJSON.makeEncoder().encode(project), as: UTF8.self)
    }
}

private struct ReconcileFixture: Decodable {
    let project: StudioProject
    let expected: ReconcileExpected
}

private struct ReconcileExpected: Decodable {
    struct Segment: Decodable {
        let id: String
        let title: String?
        let status: String
        let activeTakeId: String?
        let takes: [Take]
    }

    struct Take: Decodable {
        let id: String
        let name: String?
        let origin: String?
        let sourceIds: [String]?
        let stashedClipIds: [String]?
    }

    struct Clip: Decodable {
        let id: String
        let segmentId: String?
        let takeId: String?
    }

    let segments: [Segment]
    let clips: [Clip]
}
