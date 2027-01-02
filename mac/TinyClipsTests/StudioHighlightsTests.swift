import XCTest
@testable import TinyClips

/// Project highlights (studio-project-format.md section 20), against the fixture Windows is held
/// to as well, and the highlight helpers the Studio timeline uses.
final class StudioHighlightsTests: XCTestCase {
    private struct Fixture: Decodable {
        struct Expected: Decodable { let id: String; let start: Double?; let end: Double?; let needsReview: Bool? }
        struct Anchor: Decodable { let clipId: String; let sourceTime: Double }
        struct Mark: Decodable {
            enum CodingKeys: String, CodingKey { case name, time, start = "in", end = "out" }
            let name: String; let time: Double; let start: Anchor; let end: Anchor
        }
        struct DefaultRange: Decodable {
            let name: String; let sceneStart: Double; let sceneEnd: Double; let playhead: Double
            let start: Double; let end: Double
        }
        struct Invalid: Decodable { let name: String }

        let expectedRanges: [Expected]
        let markCases: [Mark]
        let defaultRangeCases: [DefaultRange]
        let invalidCases: [Invalid]
    }

    private func load() throws -> (StudioProject, Fixture, [String: Any]) {
        let data = try Data(contentsOf: StudioPlanFixtures.url("../timeline/project-highlights.json"))
        let fixture = try JSONDecoder().decode(Fixture.self, from: data)
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        let projectData = try JSONSerialization.data(withJSONObject: try XCTUnwrap(root["project"]))
        return (try StudioJSON.makeDecoder().decode(StudioProject.self, from: projectData), fixture, root)
    }

    func testRoundTripKeepsUnknownProperties() throws {
        let (project, _, _) = try load()
        XCTAssertEqual(project.highlights.map(\.id), ["across-cut", "two-clips", "missing-clip", "cut-away", "reversed"])
        let written = try StudioPlanFixtures.write(project)
        let reread = try StudioJSON.makeDecoder().decode(StudioProject.self, from: Data(written.utf8))
        XCTAssertEqual(reread, project)

        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(written.utf8)) as? [String: Any])
        XCTAssertEqual(json["futureProjectField"] as? String, "kept")
        let first = try XCTUnwrap((json["highlights"] as? [[String: Any]])?.first)
        XCTAssertEqual((first["futureHighlightField"] as? [String: Any])?["version"] as? Int, 5)
        XCTAssertEqual((first["in"] as? [String: Any])?["futureAnchorField"] as? String, "in")
        XCTAssertEqual((first["out"] as? [String: Any])?["futureAnchorField"] as? String, "out")

        var empty = project
        empty.highlights = []
        let emptyJSON = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(try StudioPlanFixtures.write(empty).utf8)) as? [String: Any])
        XCTAssertNil(emptyJSON["highlights"])
    }

    func testInvalidCasesAreRejected() throws {
        let (_, fixture, root) = try load()
        let cases = try XCTUnwrap(root["invalidCases"] as? [[String: Any]])
        XCTAssertEqual(cases.count, fixture.invalidCases.count)
        for invalid in cases {
            var project = try XCTUnwrap(root["project"] as? [String: Any])
            project["highlights"] = invalid["highlights"]
            if let version = invalid["schemaVersion"] { project["schemaVersion"] = version }
            let data = try JSONSerialization.data(withJSONObject: project)
            XCTAssertThrowsError(try StudioJSON.makeDecoder().decode(StudioProject.self, from: data),
                                 invalid["name"] as? String ?? "")
        }
    }

    func testRangesResolveOnTheFullTimeline() throws {
        let (project, fixture, _) = try load()
        let map = try XCTUnwrap(try StudioTimelineMap(project: project))
        let items = StudioHighlights.items(in: project, map: map)
        for expected in fixture.expectedRanges {
            let item = try XCTUnwrap(items.first { $0.key == StudioHighlightKey(segmentID: nil, id: expected.id) })
            if expected.needsReview == true {
                XCTAssertTrue(item.needsReview, expected.id)
            } else {
                let range = try XCTUnwrap(item.range, expected.id)
                XCTAssertEqual(range.lowerBound, try XCTUnwrap(expected.start), accuracy: 1e-9, expected.id)
                XCTAssertEqual(range.upperBound, try XCTUnwrap(expected.end), accuracy: 1e-9, expected.id)
            }
        }
        XCTAssertEqual(items.map(\.tag), ["A", "B", "C", "D", "E"])
    }

    func testMarkingTurnsFinishedTimeIntoAnchors() throws {
        let (project, fixture, _) = try load()
        let map = try XCTUnwrap(try StudioTimelineMap(project: project))
        for mark in fixture.markCases {
            let start = try XCTUnwrap(StudioHighlightAnchors.anchor(at: mark.time, in: map, isStart: true), mark.name)
            let end = try XCTUnwrap(StudioHighlightAnchors.anchor(at: mark.time, in: map, isStart: false), mark.name)
            XCTAssertEqual(start.clipId, mark.start.clipId, mark.name)
            XCTAssertEqual(start.sourceTime, mark.start.sourceTime, accuracy: 1e-9, mark.name)
            XCTAssertEqual(end.clipId, mark.end.clipId, mark.name)
            XCTAssertEqual(end.sourceTime, mark.end.sourceTime, accuracy: 1e-9, mark.name)
        }
    }

    func testDefaultRangeIsTheSceneCappedAtThirtySeconds() throws {
        let (project, fixture, _) = try load()
        for test in fixture.defaultRangeCases {
            let range = try XCTUnwrap(StudioHighlights.defaultRange(
                sceneStart: test.sceneStart, sceneEnd: test.sceneEnd, playhead: test.playhead), test.name)
            XCTAssertEqual(range.lowerBound, test.start, accuracy: 1e-9, test.name)
            XCTAssertEqual(range.upperBound, test.end, accuracy: 1e-9, test.name)
        }
        XCTAssertEqual(StudioHighlights.defaultRange(sceneStart: 4, sceneEnd: 4, playhead: 4, frame: 1.0 / 30,
                                                     clipStart: 2, clipEnd: 6), 2..<6)

        let map = try XCTUnwrap(try StudioTimelineMap(project: project))
        XCTAssertEqual(StudioHighlights.defaultRange(in: project, map: map, playhead: 1, frame: 1.0 / 30), 0..<5)
        XCTAssertEqual(StudioHighlights.defaultRange(in: project, map: map, playhead: 6, frame: 1.0 / 30), 5..<8)
    }

    func testShiftOWithNothingSelectedEndsAtThePlayhead() throws {
        XCTAssertEqual(StudioHighlights.rangeEnding(sceneStart: 10, playhead: 25, frame: 0.1, duration: 100), 10..<25)
        XCTAssertEqual(StudioHighlights.rangeEnding(sceneStart: 10, playhead: 60, frame: 0.1, duration: 100), 30..<60)
        // At the scene's start: 30 seconds before the playhead instead.
        XCTAssertEqual(StudioHighlights.rangeEnding(sceneStart: 40, playhead: 40, frame: 0.1, duration: 100), 10..<40)
        // At the very start: one frame from there.
        XCTAssertEqual(StudioHighlights.rangeEnding(sceneStart: 0, playhead: 0, frame: 0.1, duration: 100), 0..<0.1)

        let (project, _, _) = try load()
        let map = try XCTUnwrap(try StudioTimelineMap(project: project))
        XCTAssertEqual(StudioHighlights.rangeEnding(in: project, map: map, playhead: 4, frame: 1.0 / 30), 0..<4)
        // On the join, the clip that ends there gives the scene.
        XCTAssertEqual(StudioHighlights.rangeEnding(in: project, map: map, playhead: 5, frame: 1.0 / 30), 0..<5)
        XCTAssertEqual(StudioHighlights.rangeEnding(in: project, map: map, playhead: 7, frame: 1.0 / 30), 5..<7)
    }
    func testTagsAndNames() {
        XCTAssertEqual(StudioHighlights.tag(forIndex: 0), "A")
        XCTAssertEqual(StudioHighlights.tag(forIndex: 25), "Z")
        XCTAssertEqual(StudioHighlights.tag(forIndex: 26), "AA")
        XCTAssertEqual(StudioHighlights.tag(forIndex: 27), "AB")
        XCTAssertEqual(StudioHighlights.nextName(existing: []), "Highlight 1")
        XCTAssertEqual(StudioHighlights.nextName(existing: ["Highlight 1", "Highlight 3"]), "Highlight 2")
    }

    func testSnappingReachesSixPoints() {
        XCTAssertEqual(StudioHighlightSnap.snap(10.05, to: [12, 10], pointsPerSecond: 100), 10)
        XCTAssertEqual(StudioHighlightSnap.snap(10.1, to: [10, 12], pointsPerSecond: 100), 10.1)
        XCTAssertEqual(StudioHighlightSnap.snap(11.97, to: [10, 12], pointsPerSecond: 100), 12)
        XCTAssertEqual(StudioHighlightSnap.snap(5, to: [], pointsPerSecond: 100), 5)
    }

    func testHighlightTimingKeepsTheRangeInsideItsBounds() {
        let frame = 0.1
        let bounds = 0.0..<10.0
        XCTAssertEqual(StudioEditorModel.highlightTiming(start: 2, end: 5, part: .start, time: 3, bounds: bounds, frame: frame),
                       StudioTimeRange(start: 3, end: 5))
        XCTAssertEqual(StudioEditorModel.highlightTiming(start: 2, end: 5, part: .start, time: -1, bounds: bounds, frame: frame),
                       StudioTimeRange(start: 0, end: 5))
        XCTAssertEqual(StudioEditorModel.highlightTiming(start: 2, end: 5, part: .end, time: 12, bounds: bounds, frame: frame),
                       StudioTimeRange(start: 2, end: 10))
        XCTAssertEqual(StudioEditorModel.highlightTiming(start: 2, end: 5, part: .body, time: 8, bounds: bounds, frame: frame),
                       StudioTimeRange(start: 7, end: 10))
        // Dragging a new highlight back past where the press began turns it around.
        XCTAssertEqual(StudioEditorModel.highlightTiming(start: 4, end: 4, part: .end, time: 1, bounds: bounds, frame: frame),
                       StudioTimeRange(start: 1, end: 4))
        let short = StudioEditorModel.highlightTiming(start: 4, end: 5, part: .start, time: 5, bounds: bounds, frame: frame)
        XCTAssertEqual(short?.start ?? 0, 4.9, accuracy: 1e-9)
    }

    func testFirstHighlightUpgradesAVersionThreeProjectInOneUndoStep() throws {
        var (project, _, _) = try load()
        project.schemaVersion = 3
        project.highlights = []
        var editor = StudioEditorModel(project: project)
        let original = editor.manifest
        XCTAssertNotNil(StudioHighlightText.upgradeMessage(original))

        XCTAssertTrue(editor.setProjectHighlight(id: "h", name: "Highlight 1", range: 1..<3))
        XCTAssertEqual(editor.manifest.schemaVersion, 4)
        XCTAssertEqual(editor.manifest.highlights.map(\.id), ["h"])
        XCTAssertEqual(editor.manifest.highlights[0].start, .init(clipId: "a", sourceTime: 1))
        XCTAssertEqual(editor.manifest.highlights[0].end, .init(clipId: "a", sourceTime: 4))
        XCTAssertNoThrow(try StudioJSON.makeDecoder().decode(
            StudioProject.self, from: Data(try StudioPlanFixtures.write(editor.manifest).utf8)))

        editor.undo()
        XCTAssertEqual(editor.manifest, original)
        XCTAssertEqual(editor.manifest.schemaVersion, 3)
        XCTAssertFalse(editor.canUndo)
    }

    func testStepHighlightShowsInFinishedTime() throws {
        let data = try Data(contentsOf: StudioPlanFixtures.url("segment-export.json"))
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        var project = try StudioJSON.makeDecoder().decode(
            StudioProject.self, from: JSONSerialization.data(withJSONObject: try XCTUnwrap(root["project"])))
        let step = try XCTUnwrap(StudioSegmentExport.find(project, segmentID: "step"))
        let highlight = try StudioSegmentExport.makeHighlight(step, id: "picker", name: "Open the picker", range: 0.5..<2.5)
        project.plan?.segments[1].highlights = [highlight]

        let item = try XCTUnwrap(StudioHighlights.items(in: project).first { $0.key == StudioHighlightKey(segmentID: "step", id: "picker") })
        XCTAssertEqual(item.tag, "2")
        let range = try XCTUnwrap(item.range)
        XCTAssertEqual(range.lowerBound, 0.5 + step.origin, accuracy: 1e-9)
        XCTAssertEqual(range.upperBound, 2.5 + step.origin, accuracy: 1e-9)
        XCTAssertEqual(item.bounds, step.origin..<(step.origin + step.duration))
    }
}

/// The guide drawn through every timeline row while an edge is dragged, against the same
/// two-clip fixture as the Windows tests.
extension StudioHighlightsTests {
    func testALaneDragIsShownOnTheNarrationRowsAtTheSelectedClipsProjectTime() throws {
        let (project, _, _) = try load()
        let map = try XCTUnwrap(try StudioTimelineMap(project: project))

        XCTAssertEqual(StudioDragGuide.at(sourceTime: 3, timeline: map, clipID: "a", recording: nil),
                       StudioDragGuide(sourceTime: 3, projectTime: 2))
        XCTAssertEqual(StudioDragGuide.at(sourceTime: 9, timeline: map, clipID: "b", recording: nil),
                       StudioDragGuide(sourceTime: 9, projectTime: 7.5))
        XCTAssertNil(StudioDragGuide.at(sourceTime: .nan, timeline: map, clipID: "a", recording: nil))
    }

    func testANarrationDragIsShownOnTheLanesOnlyWhileItIsOnTheSelectedClip() throws {
        let (project, _, _) = try load()
        let map = try XCTUnwrap(try StudioTimelineMap(project: project))

        XCTAssertEqual(StudioDragGuide.at(projectTime: 2, timeline: map, clipID: "a", recording: nil),
                       StudioDragGuide(sourceTime: 3, projectTime: 2))
        XCTAssertEqual(StudioDragGuide.at(projectTime: 7.5, timeline: map, clipID: "a", recording: nil),
                       StudioDragGuide(sourceTime: nil, projectTime: 7.5))
        XCTAssertEqual(StudioDragGuide.at(projectTime: 7.5, timeline: map, clipID: "b", recording: nil),
                       StudioDragGuide(sourceTime: 9, projectTime: 7.5))
        XCTAssertEqual(StudioDragGuide.at(projectTime: 4, timeline: map, clipID: "b", recording: nil),
                       StudioDragGuide(sourceTime: nil, projectTime: 4))
        XCTAssertNil(StudioDragGuide.at(projectTime: .infinity, timeline: map, clipID: "a", recording: nil))
    }

    func testASingleRecordingsProjectTimeIsItsOutputTime() {
        // Trimmed to start at 2, with 5 to 6 cut: source 7 plays at 4.
        let recording = StudioTimeMap(sourceDuration: 40, edits: StudioEdits(
            trimStart: 2, trimEnd: 20, cuts: [StudioTimeRange(start: 5, end: 6)]))

        XCTAssertEqual(StudioDragGuide.at(sourceTime: 7, timeline: nil, clipID: nil, recording: recording),
                       StudioDragGuide(sourceTime: 7, projectTime: 4))
        XCTAssertEqual(StudioDragGuide.at(projectTime: 4, timeline: nil, clipID: nil, recording: recording),
                       StudioDragGuide(sourceTime: 7, projectTime: 4))
        XCTAssertEqual(StudioDragGuide.at(projectTime: -1, timeline: nil, clipID: nil, recording: recording),
                       StudioDragGuide(sourceTime: nil, projectTime: -1))
        XCTAssertEqual(StudioDragGuide.at(projectTime: 30, timeline: nil, clipID: nil, recording: recording),
                       StudioDragGuide(sourceTime: nil, projectTime: 30))
    }

    func testABlockIsGuidedByTheEdgeHeldOrByItsStartWhenMoved() {
        XCTAssertEqual(StudioDragGuide.edge(of: .start, start: 1, end: 3), 1)
        XCTAssertEqual(StudioDragGuide.edge(of: .end, start: 1, end: 3), 3)
        XCTAssertEqual(StudioDragGuide.edge(of: .body, start: 1, end: 3), 1)
        XCTAssertEqual(StudioDragGuide(sourceTime: 3, projectTime: 7).time(onProjectClock: false), 3)
        XCTAssertEqual(StudioDragGuide(sourceTime: 3, projectTime: 7).time(onProjectClock: true), 7)
    }
}